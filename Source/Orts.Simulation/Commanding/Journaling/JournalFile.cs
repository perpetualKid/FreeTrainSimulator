using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;

using MemoryPack;

using NuGet.Versioning;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Single writer for a new journal. The caller owns the exclusive asynchronous file stream.</summary>
    internal sealed class JournalFile
    {
        internal const int MaxInputsPerBatch = 1024;
        internal const int MaxStepsPerBatch = 8192;
        internal const int MaxInputBytes = 256;
        private const int MaxHeaderBytes = 4096;
        private const int BatchHeaderBytes = 2 * sizeof(long) + sizeof(double) + sizeof(int);
        private const int MaxBatchBytes = BatchHeaderBytes + MaxInputsPerBatch * (sizeof(int) + MaxInputBytes);
        private const int MaxStepBatchBytes = MaxBatchBytes + sizeof(int) + MaxStepsPerBatch * sizeof(double) + MaxInputsPerBatch * sizeof(int);
        private const int FramePrefixBytes = 2 * sizeof(int);
        private const int FrameOverhead = FramePrefixBytes + SHA256.HashSizeInBytes;

        private readonly FileStream stream;
        private long acknowledgedOffset;
        private long nextBatch = 1;
        private long nextSequence = 1;
        private double committedClock;
        private ReadOnlyMemory<byte> pendingFrame;
        private int pendingCount;
        private double pendingClock;
        private int writing;

        internal bool HasPendingBatch => !pendingFrame.IsEmpty;

        internal JournalHeader Header { get; }
        /// <summary>Gets whether batches record simulation step durations and input positions.</summary>
        internal bool RecordsSteps { get; }
        internal long NextBatchNumber => nextBatch;


        private JournalFile(FileStream stream, JournalHeader header, bool recordsSteps)
        {
            this.stream = stream;
            Header = header;
            RecordsSteps = recordsSteps;
            committedClock = header.ClockTime;
            acknowledgedOffset = stream.Position;
        }

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, null, cancellationToken);

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, predecessor, false, cancellationToken);

        internal static async Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, bool recordsSteps, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream);
            cancellationToken.ThrowIfCancellationRequested();
            if (!stream.CanWrite || !stream.CanSeek || !stream.IsAsync || stream.Position != 0 || stream.Length != 0)
                throw new ArgumentException("Journal creation requires an empty, exclusive asynchronous file.", nameof(stream));

            JournalHeader header = new JournalHeader(VersionInfo.Version, sessionId, baselineId, baselineClock, predecessor);
            byte[] encodedHeader = MemoryPackSerializer.Serialize(header);
            
            if (encodedHeader.Length > MaxHeaderBytes)
                throw new InvalidDataException("Journal header exceeds the supported size.");
            
            byte[] frame = new byte[FrameOverhead + encodedHeader.Length];
            encodedHeader.CopyTo(frame.AsSpan(FramePrefixBytes));
            SealFrame(frame, recordsSteps);
            await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
            return new JournalFile(stream, header, recordsSteps);
        }

        internal JournalPredecessor GetDrainedBoundary(double clock)
        {
            return HasPendingBatch || clock != committedClock
                ? throw new InvalidOperationException("The journal did not drain through the requested simulation boundary.")
                : new JournalPredecessor(Header.BaselineId, nextBatch - 1, nextSequence - 1);
        }

        /// <summary>Freezes and appends the next batch; after an I/O failure retry the same bytes before appending again.</summary>
        internal Task AppendAsync(double clockTime, IReadOnlyList<IJournalInput> inputs, CancellationToken cancellationToken) => AppendBatchAsync(clockTime, inputs, null, null, false, cancellationToken);

        /// <summary>Appends a step-recording batch; each input position is the number of preceding completed steps.</summary>
        internal Task AppendAsync(double clockTime, IReadOnlyList<IJournalInput> inputs, IReadOnlyList<double> steps, IReadOnlyList<int> inputStepPositions, CancellationToken cancellationToken)
            => AppendBatchAsync(clockTime, inputs, steps, inputStepPositions, true, cancellationToken);

        private async Task AppendBatchAsync(double clockTime, IReadOnlyList<IJournalInput> inputs, IReadOnlyList<double> steps, IReadOnlyList<int> inputStepPositions, bool recordsSteps, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(inputs);
            if (recordsSteps)
            {
                ArgumentNullException.ThrowIfNull(steps);
                ArgumentNullException.ThrowIfNull(inputStepPositions);
            }
            EnterWriter(cancellationToken);
            try
            {
                if (!pendingFrame.IsEmpty)
                    throw new InvalidOperationException("Retry the unacknowledged journal batch before appending another.");
                if (RecordsSteps != recordsSteps)
                    throw new InvalidOperationException("The append overload must match the journal's step-recording mode.");
                int count = inputs.Count;
                if (count > MaxInputsPerBatch || nextBatch == long.MaxValue || nextSequence > long.MaxValue - count)
                    throw new InvalidDataException("Journal batch exceeds the supported input count or sequence range.");
                pendingFrame = EncodeBatch(nextBatch, nextSequence, committedClock, clockTime, RecordsSteps, inputs, steps, inputStepPositions);
                pendingCount = count;
                pendingClock = clockTime;
                await WritePendingAsync(false, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref writing, 0);
            }
        }

        internal async Task RetryPendingAsync(CancellationToken cancellationToken)
        {
            EnterWriter(cancellationToken);
            try
            {
                if (pendingFrame.IsEmpty)
                    throw new InvalidOperationException("There is no unacknowledged journal batch to retry.");
                await WritePendingAsync(true, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref writing, 0);
            }
        }

        private void EnterWriter(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref writing, 1, 0) != 0)
                throw new InvalidOperationException("Journal writes must not overlap.");
        }

        private async Task WritePendingAsync(bool retry, CancellationToken cancellationToken)
        {
            if (retry)
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            cancellationToken.ThrowIfCancellationRequested();
            if (stream.Length < acknowledgedOffset || (!retry && stream.Length != acknowledgedOffset))
                throw new IOException("Journal length no longer matches the acknowledged prefix.");
            if (retry && stream.Length > acknowledgedOffset)
                stream.SetLength(acknowledgedOffset);
            stream.Position = acknowledgedOffset;
            await stream.WriteAsync(pendingFrame, cancellationToken).ConfigureAwait(false);
            await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
            acknowledgedOffset = stream.Position;
            committedClock = pendingClock;
            nextSequence += pendingCount;
            nextBatch++;
            pendingFrame = default;
        }

        internal static ReadOnlyMemory<byte> EncodeMarkerBatch(JournalBatch batch, int markerIndex, double previousClock, bool recordsSteps)
        {
            int count = markerIndex + 1;
            ImmutableArray<double> steps = recordsSteps ? batch.Steps[..batch.InputStepPositions[markerIndex]] : [];
            return EncodeBatch(batch.Number, batch.FirstSequence, previousClock, batch.Inputs[markerIndex].ClockTime, recordsSteps,
                batch.Inputs[..count], steps, recordsSteps ? batch.InputStepPositions[..count] : []);
        }

        private static ReadOnlyMemory<byte> EncodeBatch(long number, long sequence, double previousClock, double clockTime, bool recordsSteps,
            IReadOnlyList<IJournalInput> inputs, IReadOnlyList<double> steps, IReadOnlyList<int> inputStepPositions)
        {
            int count = inputs.Count;
            ValidateHorizon(clockTime, previousClock);
            int stepBytes = 0;
            if (recordsSteps)
            {
                ValidateStepTimeline(previousClock, clockTime, inputs, steps, inputStepPositions);
                stepBytes = sizeof(int) + steps.Count * sizeof(double) + count * sizeof(int);
            }
            byte[] frame = new byte[FrameOverhead + BatchHeaderBytes + stepBytes + count * (sizeof(int) + MaxInputBytes)];
            Span<byte> payload = frame.AsSpan(FramePrefixBytes);
            BinaryPrimitives.WriteInt64LittleEndian(payload, number);
            BinaryPrimitives.WriteInt64LittleEndian(payload[sizeof(long)..], sequence);
            BinaryPrimitives.WriteDoubleLittleEndian(payload[(2 * sizeof(long))..], clockTime);
            BinaryPrimitives.WriteInt32LittleEndian(payload[(BatchHeaderBytes - sizeof(int))..], count);
            int offset = BatchHeaderBytes;
            if (recordsSteps)
            {
                // The step block precedes the existing encoded inputs: count, durations, then one position per input.
                BinaryPrimitives.WriteInt32LittleEndian(payload[offset..], steps.Count);
                offset += sizeof(int);
                for (int index = 0; index < steps.Count; index++)
                {
                    BinaryPrimitives.WriteDoubleLittleEndian(payload[offset..], steps[index]);
                    offset += sizeof(double);
                }
                for (int index = 0; index < count; index++)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(payload[offset..], inputStepPositions[index]);
                    offset += sizeof(int);
                }
            }
            for (int index = 0; index < count; index++)
            {
                IJournalInput input = inputs[index];
                if (!recordsSteps)
                {
                    ValidateInputClock(input, previousClock, clockTime);
                    previousClock = input.ClockTime;
                }
                (JournalInputKind kind, byte[] encoded) = JournalPayloadCodec.EncodeInput(input);
                if (encoded.Length is <= 0 or >= MaxInputBytes)
                    throw new InvalidDataException("Journal input exceeds the supported size.");
                // Negative lengths mark tagged inputs and are rejected by pre-tag readers.
                BinaryPrimitives.WriteInt32LittleEndian(payload[offset..], -(encoded.Length + 1));
                offset += sizeof(int);
                payload[offset++] = (byte)kind;
                encoded.CopyTo(payload[offset..]);
                offset += encoded.Length;
            }
            Memory<byte> result = frame.AsMemory(0, FrameOverhead + offset);
            SealFrame(result.Span, false);
            return result;
        }

        /// <summary>Scans an inactive journal without changing it. The visitor must stage data, not apply inputs: later batches may fail validation.</summary>
        internal static Task<JournalScanResult> ScanAsync(string filePath, Action<JournalBatch> visitBatch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(visitBatch);
            return ScanUntilAsync(filePath, batch =>
            {
                visitBatch(batch);
                return true;
            }, cancellationToken);
        }

        /// <summary>Scans validated batches until the visitor returns false or the journal ends.</summary>
        internal static async Task<JournalScanResult> ScanUntilAsync(string filePath, Func<JournalBatch, bool> visitBatch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(visitBatch);
            cancellationToken.ThrowIfCancellationRequested();
            using (FileStream source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] frame = new byte[Math.Max(MaxHeaderBytes, MaxStepBatchBytes) + FrameOverhead];
                int storedHeaderLength = await ReadFrameAsync(source, frame, 1, MaxHeaderBytes, true, cancellationToken).ConfigureAwait(false);
                if (storedHeaderLength == 0)
                    throw new InvalidDataException("Journal session header is incomplete.");

                bool recordsSteps = storedHeaderLength < 0;
                int headerLength = recordsSteps ? ~storedHeaderLength : storedHeaderLength;
                JournalHeader header = JournalPayloadCodec.Decode<JournalHeader>(frame.AsSpan(FramePrefixBytes, headerLength));
                if (!NuGetVersion.TryParse(header.Version, out NuGetVersion minimumVersion))
                    throw new InvalidDataException("Journal header does not contain a valid application version.");
                if (VersionInfo.CurrentVersion.CompareTo(minimumVersion) < 0)
                    throw new InvalidDataException($"Journal requires FreeTrainSimulator {minimumVersion.ToNormalizedString()} or newer.");

                long validLength = source.Position;
                long lastBatchOffset = validLength;
                double lastBatchStartClock = header.ClockTime;
                long number = 1;
                long firstSequence = 1;
                double clock = header.ClockTime;
                while (source.Position < source.Length)
                {
                    int length = await ReadFrameAsync(source, frame, recordsSteps ? BatchHeaderBytes + sizeof(int) : BatchHeaderBytes,
                        recordsSteps ? MaxStepBatchBytes : MaxBatchBytes, false, cancellationToken).ConfigureAwait(false);
                    if (length == 0)
                        return CreateScanResult(incompleteTail: true);
                    JournalBatch batch = DecodeBatch(frame.AsSpan(FramePrefixBytes, length), number, firstSequence, clock, recordsSteps);
                    bool continueScanning = visitBatch(batch);
                    lastBatchOffset = validLength;
                    lastBatchStartClock = clock;
                    validLength = source.Position;
                    if (!continueScanning)
                        break;
                    number++;
                    firstSequence += batch.Inputs.Length;
                    clock = batch.ClockTime;
                }
                cancellationToken.ThrowIfCancellationRequested();
                return CreateScanResult(incompleteTail: false);

                JournalScanResult CreateScanResult(bool incompleteTail) => new JournalScanResult
                {
                    Header = header,
                    ValidLength = validLength,
                    IncompleteTail = incompleteTail,
                    RecordsSteps = recordsSteps,
                    LastBatchOffset = lastBatchOffset,
                    LastBatchStartClock = lastBatchStartClock,
                };
            }
        }

        private static JournalBatch DecodeBatch(ReadOnlySpan<byte> payload, long number, long firstSequence, double previousClock, bool recordsSteps)
        {
            if (payload.Length < BatchHeaderBytes || number == long.MaxValue
                || BinaryPrimitives.ReadInt64LittleEndian(payload) != number
                || BinaryPrimitives.ReadInt64LittleEndian(payload[sizeof(long)..]) != firstSequence)
                throw new InvalidDataException("Invalid journal batch identity or input sequence.");

            double clock = BinaryPrimitives.ReadDoubleLittleEndian(payload[(2 * sizeof(long))..]);
            ValidateHorizon(clock, previousClock);
            int count = BinaryPrimitives.ReadInt32LittleEndian(payload[(BatchHeaderBytes - sizeof(int))..]);
            payload = payload[BatchHeaderBytes..];

            if (count is < 0 or > MaxInputsPerBatch || count > payload.Length / (sizeof(int) + 1) || firstSequence > long.MaxValue - count)
                throw new InvalidDataException("Invalid journal batch input count.");

            double[] steps = [];
            int[] inputStepPositions = [];
            if (recordsSteps)
            {
                int stepCount = BinaryPrimitives.ReadInt32LittleEndian(payload);
                payload = payload[sizeof(int)..];
                if (stepCount is < 0 or > MaxStepsPerBatch || stepCount * sizeof(double) + count * sizeof(int) > payload.Length)
                    throw new InvalidDataException("Invalid journal batch step count or missing input positions.");
                steps = new double[stepCount];
                for (int index = 0; index < stepCount; index++)
                {
                    steps[index] = BinaryPrimitives.ReadDoubleLittleEndian(payload);
                    payload = payload[sizeof(double)..];
                }
                inputStepPositions = new int[count];
                for (int index = 0; index < count; index++)
                {
                    inputStepPositions[index] = BinaryPrimitives.ReadInt32LittleEndian(payload);
                    payload = payload[sizeof(int)..];
                }
            }

            IJournalInput[] inputs = new IJournalInput[count];
            
            for (int index = 0; index < count; index++)
            {
                if (payload.Length < sizeof(int))
                    throw new InvalidDataException("Missing journal input length.");
                int storedLength = BinaryPrimitives.ReadInt32LittleEndian(payload);
                payload = payload[sizeof(int)..];
                if (storedLength is < -MaxInputBytes or 0 or > MaxInputBytes)
                    throw new InvalidDataException("Invalid journal input length.");
                bool tagged = storedLength < 0;
                int length = Math.Abs(storedLength);
                if (length > payload.Length || (tagged && length < 2))
                    throw new InvalidDataException("Invalid journal input length.");
                IJournalInput input = tagged
                    ? JournalPayloadCodec.DecodeInput((JournalInputKind)payload[0], payload[1..length])
                    : JournalPayloadCodec.Decode<JournalBrakeInput>(payload[..length]);
                if (!recordsSteps)
                {
                    ValidateInputClock(input, previousClock, clock);
                    previousClock = input.ClockTime;
                }
                inputs[index] = input;
                payload = payload[length..];
            }

            if (!payload.IsEmpty)
                throw new InvalidDataException("Unexpected bytes after the final journal input.");
            if (recordsSteps)
                ValidateStepTimeline(previousClock, clock, inputs, steps, inputStepPositions);
            // These arrays are owned by the decoder and are no longer mutated after validation.
            return new JournalBatch
            {
                Number = number,
                FirstSequence = firstSequence,
                ClockTime = clock,
                Inputs = ImmutableCollectionsMarshal.AsImmutableArray(inputs),
                Steps = ImmutableCollectionsMarshal.AsImmutableArray(steps),
                InputStepPositions = ImmutableCollectionsMarshal.AsImmutableArray(inputStepPositions),
            };
        }

        private static void ValidateStepTimeline(double clock, double horizon, IReadOnlyList<IJournalInput> inputs,
            IReadOnlyList<double> steps, IReadOnlyList<int> inputStepPositions)
        {
            if (steps.Count > MaxStepsPerBatch || inputStepPositions.Count != inputs.Count)
                throw new InvalidDataException("Journal batch has too many steps or a mismatched input position count.");

            int inputIndex = 0;
            for (int position = 0; position <= steps.Count; position++)
            {
                while (inputIndex < inputs.Count && inputStepPositions[inputIndex] == position)
                {
                    IJournalInput input = inputs[inputIndex++];
                    if (input == null || input.ClockTime != clock)
                        throw new InvalidDataException("Journal input clock must match the clock at its step position.");
                }
                if (position == steps.Count)
                    break;

                double duration = steps[position];
                if (!double.IsFinite(duration) || duration < 0)
                    throw new InvalidDataException("Journal step durations must be finite and nonnegative.");
                clock += duration;
                if (!double.IsFinite(clock))
                    throw new InvalidDataException("Accumulated journal step clock must be finite.");
            }

            if (inputIndex != inputs.Count)
                throw new InvalidDataException("Journal input step positions must be ordered and within the batch.");
            if (clock != horizon)
                throw new InvalidDataException("Journal step durations must reach the exact commit clock.");
        }

        private static void ValidateHorizon(double clock, double previousClock)
        {
            if (!double.IsFinite(clock) || clock < previousClock)
                throw new InvalidDataException("Journal commit clocks must be finite and nondecreasing.");
        }

        private static void ValidateInputClock(IJournalInput input, double previousClock, double horizon)
        {
            if (input == null || !double.IsFinite(input.ClockTime) || input.ClockTime < previousClock || input.ClockTime > horizon)
                throw new InvalidDataException("Journal input is missing or outside its ordered commit boundary.");
        }

        private static void SealFrame(Span<byte> frame, bool recordsStepsHeader)
        {
            int length = frame.Length - FrameOverhead;
            // A negative header length rejects this mode in older readers, even before the first batch.
            int storedLength = recordsStepsHeader ? ~length : length;
            BinaryPrimitives.WriteInt32LittleEndian(frame, storedLength);
            BinaryPrimitives.WriteInt32LittleEndian(frame[sizeof(int)..], ~storedLength);
            // Bind the discriminator to the checksum without changing legacy frames.
            int checksumStart = recordsStepsHeader ? 0 : FramePrefixBytes;
            _ = SHA256.HashData(frame[checksumStart..^SHA256.HashSizeInBytes], frame[^SHA256.HashSizeInBytes..]);
        }

        private static async ValueTask<int> ReadFrameAsync(FileStream source, byte[] frame, int minLength, int maxLength,
            bool headerFrame, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length - source.Position < FramePrefixBytes)
                return 0;

            await source.ReadExactlyAsync(frame.AsMemory(0, FramePrefixBytes), cancellationToken).ConfigureAwait(false);
            int storedLength = BinaryPrimitives.ReadInt32LittleEndian(frame);
            bool recordsStepsHeader = headerFrame && storedLength < 0;
            int length = recordsStepsHeader ? ~storedLength : storedLength;
            
            if (length < minLength || length > maxLength || BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(sizeof(int))) != ~storedLength)
                throw new InvalidDataException("Invalid journal frame length.");
            
            int bodyLength = length + SHA256.HashSizeInBytes;
            
            if (source.Length - source.Position < bodyLength)
                return 0;
            
            await source.ReadExactlyAsync(frame.AsMemory(FramePrefixBytes, bodyLength), cancellationToken).ConfigureAwait(false);
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            int checksumStart = recordsStepsHeader ? 0 : FramePrefixBytes;
            int checksumOffset = FramePrefixBytes + length;
            _ = SHA256.HashData(frame.AsSpan(checksumStart, checksumOffset - checksumStart), hash);
            
            return !hash.SequenceEqual(frame.AsSpan(checksumOffset, SHA256.HashSizeInBytes))
                ? throw new InvalidDataException("Journal frame checksum does not match.")
                : storedLength;
        }
    }
}
