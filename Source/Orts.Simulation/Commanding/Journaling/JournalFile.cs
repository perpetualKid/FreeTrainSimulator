using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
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
    internal sealed partial class JournalFile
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
        private double committedRouteClock;
        private ReadOnlyMemory<byte> pendingFrame;
        private int pendingCount;
        private double pendingClock;
        private double pendingRouteClock;
        private int writing;

        internal bool HasPendingBatch => !pendingFrame.IsEmpty;

        internal JournalHeader Header { get; }
        /// <summary>Gets whether batches record simulation step durations and input positions.</summary>
        internal bool RecordsSteps { get; }
        internal long NextBatchNumber => nextBatch;
        internal ReadOnlySpan<byte> LastCommitChecksum => lastCommitChecksum;


        private JournalFile(FileStream stream, JournalHeader header, bool recordsSteps, int batchesPerFile, TimeProvider developmentRolloverClock)
        {
            this.stream = stream;
            Header = header;
            RecordsSteps = recordsSteps;
            this.batchesPerFile = batchesPerFile;
            this.developmentRolloverClock = developmentRolloverClock;
            partStarted = developmentRolloverClock?.GetTimestamp() ?? 0;
            committedClock = header.JournalTime ?? header.ClockTime;
            committedRouteClock = header.ClockTime;
            acknowledgedOffset = stream.Position;
        }

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, null, cancellationToken);

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, predecessor, false, cancellationToken);

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, bool recordsSteps, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, predecessor, recordsSteps, int.MaxValue, cancellationToken);

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, bool recordsSteps, int batchesPerFile, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, predecessor, recordsSteps, batchesPerFile, null, cancellationToken);

        internal static Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, bool recordsSteps, int batchesPerFile, TimeProvider developmentRolloverClock, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, predecessor, recordsSteps, batchesPerFile, developmentRolloverClock, null, cancellationToken);

        internal static async Task<JournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            JournalPredecessor predecessor, bool recordsSteps, int batchesPerFile, TimeProvider developmentRolloverClock, double? journalTime, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchesPerFile);
            cancellationToken.ThrowIfCancellationRequested();
            if (!stream.CanWrite || !stream.CanSeek || !stream.IsAsync || stream.Position != 0 || stream.Length != 0)
                throw new ArgumentException("Journal creation requires an empty, exclusive asynchronous file.", nameof(stream));
            if (journalTime.HasValue && !recordsSteps)
                throw new ArgumentException("A split-clock journal requires step recording.", nameof(recordsSteps));

            JournalHeader header = new JournalHeader(VersionInfo.Version, sessionId, baselineId, baselineClock, predecessor, journalTime);
            byte[] encodedHeader = MemoryPackSerializer.Serialize(header);
            
            if (encodedHeader.Length > MaxHeaderBytes)
                throw new InvalidDataException("Journal header exceeds the supported size.");
            
            byte[] frame = new byte[FrameOverhead + encodedHeader.Length];
            encodedHeader.CopyTo(frame.AsSpan(FramePrefixBytes));
            SealFrame(frame, recordsSteps, journalTime.HasValue);
            if (batchesPerFile != int.MaxValue)
                await stream.WriteAsync(ContinuationSignature, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
            return new JournalFile(stream, header, recordsSteps, batchesPerFile, developmentRolloverClock);
        }

        /// <summary>Returns the predecessor at the committed scheduler clock, or the shared clock in legacy mode.</summary>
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
                pendingFrame = EncodeBatch(nextBatch, nextSequence, committedClock, Header.JournalTime.HasValue ? committedRouteClock : null,
                    clockTime, RecordsSteps, inputs, steps, inputStepPositions, out pendingRouteClock);
                pendingCount = count;
                pendingClock = clockTime;
                rotatePendingBatch = nextBatch - firstBatchInPart >= batchesPerFile || DevelopmentRolloverDue(0);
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
            if (rotatePendingBatch)
                await PublishContinuationAsync(cancellationToken).ConfigureAwait(false);
            else if (partNumber == 0)
                await AppendPendingFrameAsync(stream, retry, cancellationToken).ConfigureAwait(false);
            else
            {
                FileStream part = OpenPart(ContinuationPath(stream.Name, partNumber), FileMode.Open, FileAccess.Write, FileShare.None);
                await using (part.ConfigureAwait(false))
                { 
                    await AppendPendingFrameAsync(part, retry, cancellationToken).ConfigureAwait(false);
                }
            }
            lastCommitChecksum = pendingFrame.Span[^SHA256.HashSizeInBytes..].ToArray();
            committedClock = pendingClock;
            committedRouteClock = pendingRouteClock;
            nextSequence += pendingCount;
            nextBatch++;
            pendingFrame = default;
            if (partNumber != 0)
            {
                try
                {
                    // The locked root doubles as the catalog's advisory freshness hint.
                    File.SetLastWriteTimeUtc(stream.SafeFileHandle, DateTime.UtcNow);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Could not update recovery journal timestamp for '{stream.Name}': {error.Message}");
                }
            }
        }

        private async Task AppendPendingFrameAsync(FileStream destination, bool retry, CancellationToken cancellationToken)
        {
            if (destination.Length < acknowledgedOffset || (!retry && destination.Length != acknowledgedOffset))
                throw new IOException("Journal length no longer matches the acknowledged prefix.");
            if (retry && destination.Length > acknowledgedOffset)
                destination.SetLength(acknowledgedOffset);
            destination.Position = acknowledgedOffset;
            await destination.WriteAsync(pendingFrame, cancellationToken).ConfigureAwait(false);
            await destination.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
            acknowledgedOffset = destination.Position;
        }

        internal static ReadOnlyMemory<byte> EncodeMarkerBatch(JournalBatch batch, int markerIndex, double previousClock, bool recordsSteps) => EncodeMarkerBatch(batch, markerIndex, previousClock, null, recordsSteps);

        internal static ReadOnlyMemory<byte> EncodeMarkerBatch(JournalBatch batch, int markerIndex, double previousClock, double? previousRouteClock, bool recordsSteps)
        {
            if (batch.SplitTimeline != previousRouteClock.HasValue || (previousRouteClock.HasValue && previousRouteClock.Value != batch.StartRouteClock))
                throw new InvalidDataException("The marker batch does not match its clock boundary.");

            int count = markerIndex + 1;
            ImmutableArray<double> steps = recordsSteps ? batch.Steps[..batch.InputStepPositions[markerIndex]] : [];
            double clockTime = previousRouteClock.HasValue ? batch.JournalTimeAtStep(previousClock, steps.Length) : batch.Inputs[markerIndex].ClockTime;
            return EncodeBatch(batch.Number, batch.FirstSequence, previousClock, previousRouteClock, clockTime, recordsSteps,
                batch.Inputs[..count], steps, recordsSteps ? batch.InputStepPositions[..count] : [], out _);
        }

        private static ReadOnlyMemory<byte> EncodeBatch(long number, long sequence, double previousClock, double? previousRouteClock, double clockTime,
            bool recordsSteps, IReadOnlyList<IJournalInput> inputs, IReadOnlyList<double> steps, IReadOnlyList<int> inputStepPositions, out double endRouteClock)
        {
            int count = inputs.Count;
            ValidateHorizon(clockTime, previousClock);
            int stepBytes = 0;
            endRouteClock = clockTime;
            if (recordsSteps)
            {
                endRouteClock = ValidateStepTimeline(previousClock, previousRouteClock, clockTime, inputs, steps, inputStepPositions);
                stepBytes = sizeof(int) + steps.Count * sizeof(double) + count * sizeof(int);
            }
            else if (previousRouteClock.HasValue)
            {
                throw new InvalidDataException("A split-clock journal requires step recording.");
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
        internal static Task<JournalScanResult> ScanUntilAsync(string filePath, Func<JournalBatch, bool> visitBatch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(visitBatch);
            return ScanUntilAsync(filePath, (batch, _, _, _) => ValueTask.FromResult(visitBatch(batch)), int.MaxValue, cancellationToken);
        }

        internal static async Task<JournalScanResult> ScanUntilAsync(string filePath, Func<JournalBatch, double, bool, ReadOnlyMemory<byte>, ValueTask<bool>> visitBatch, int maxFileExtents, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(visitBatch);
            cancellationToken.ThrowIfCancellationRequested();
            using (FileStream source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] frame = new byte[Math.Max(MaxHeaderBytes, MaxStepBatchBytes) + FrameOverhead];
                bool supportsContinuation = await ReadContinuationSignatureAsync(source, frame, cancellationToken).ConfigureAwait(false);
                int storedHeaderLength = await ReadFrameAsync(source, frame, 1, MaxHeaderBytes, true, cancellationToken).ConfigureAwait(false);
                if (storedHeaderLength == 0)
                    throw new InvalidDataException("Journal session header is incomplete.");

                bool recordsSteps = storedHeaderLength < 0;
                bool splitTimeline = storedHeaderLength < ~MaxHeaderBytes;
                int headerLength = HeaderPayloadLength(storedHeaderLength);
                JournalHeader header = JournalPayloadCodec.Decode<JournalHeader>(frame.AsSpan(FramePrefixBytes, headerLength));
                if (splitTimeline != header.JournalTime.HasValue)
                    throw new InvalidDataException("Journal header framing does not match its clock mode.");
                if (!NuGetVersion.TryParse(header.Version, out NuGetVersion minimumVersion))
                    throw new InvalidDataException("Journal header does not contain a valid application version.");
                if (VersionInfo.CurrentVersion.CompareTo(minimumVersion) < 0)
                    throw new InvalidDataException($"Journal requires FreeTrainSimulator {minimumVersion.ToNormalizedString()} or newer.");

                long validLength = source.Position;
                long lastBatchOffset = validLength;
                double lastBatchStartClock = header.JournalTime ?? header.ClockTime;
                double lastBatchStartRouteClock = header.ClockTime;
                long number = 1;
                long firstSequence = 1;
                double clock = lastBatchStartClock;
                double routeClock = header.ClockTime;
                string lastPart = filePath;
                long part = 0;
                string previousChecksum = null;
                ImmutableArray<JournalFileExtent>.Builder extents = maxFileExtents > 0 ? ImmutableArray.CreateBuilder<JournalFileExtent>() : null;

                (bool finished, bool incompleteTail) = await ScanPartAsync(source).ConfigureAwait(false);
                while (supportsContinuation && !finished && !incompleteTail)
                {
                    string continuation = ContinuationPath(filePath, part + 1);
                    using (FileStream next = OpenContinuationIfPresent(continuation))
                    {
                        if (next == null)
                        {
                            if (HasLaterContinuation(filePath, part))
                                throw new InvalidDataException("Journal continuation files have a gap.");
                            break;
                        }

                        if (extents != null && extents.Count == maxFileExtents - 1)
                            throw new InvalidDataException("The selected history exceeds the portable replay file-count limit.");
                        extents?.Add(new JournalFileExtent { Path = lastPart, Length = validLength });
                        ValidateContinuation(await ReadFrameAsync(next, frame, 1, MaxHeaderBytes, false, cancellationToken).ConfigureAwait(false));
                        lastPart = continuation;
                        part++;
                        validLength = next.Position;
                        long firstBatchInContinuation = number;
                        (finished, incompleteTail) = await ScanPartAsync(next).ConfigureAwait(false);
                        if (number == firstBatchInContinuation)
                            throw new InvalidDataException("A published continuation must contain a complete first batch.");
                    }
                }
                if (supportsContinuation && incompleteTail && HasLaterContinuation(filePath, part))
                    throw new InvalidDataException("A journal continuation follows an incomplete batch.");
                cancellationToken.ThrowIfCancellationRequested();
                extents?.Add(new JournalFileExtent { Path = lastPart, Length = validLength });

                return new JournalScanResult
                {
                    Header = header,
                    ValidLength = validLength,
                    Files = extents?.ToImmutable() ?? [],
                    LastPart = part,
                    LastPartPath = lastPart,
                    IncompleteTail = incompleteTail,
                    RecordsSteps = recordsSteps,
                    LastBatchOffset = lastBatchOffset,
                    LastBatchStartClock = lastBatchStartClock,
                    LastBatchStartRouteClock = lastBatchStartRouteClock,
                };

                void ValidateContinuation(int length)
                {
                    if (length == 0 || previousChecksum == null)
                        throw new InvalidDataException("Journal continuation header is incomplete or has no predecessor.");
                    JournalContinuationHeader link = JournalPayloadCodec.Decode<JournalContinuationHeader>(frame.AsSpan(FramePrefixBytes, length));
                    if (link.SessionId != header.SessionId || link.BaselineId != header.BaselineId || link.PartNumber != part + 1
                        || link.NextBatch != number || link.NextSequence != firstSequence || link.ClockTime != clock || link.PreviousChecksum != previousChecksum)
                        throw new InvalidDataException("Journal continuation does not match its committed predecessor.");
                }

                async Task<(bool Finished, bool IncompleteTail)> ScanPartAsync(FileStream current)
                {
                    while (current.Position < current.Length)
                    {
                        int length = await ReadFrameAsync(current, frame, recordsSteps ? BatchHeaderBytes + sizeof(int) : BatchHeaderBytes,
                            recordsSteps ? MaxStepBatchBytes : MaxBatchBytes, false, cancellationToken).ConfigureAwait(false);
                        if (length == 0)
                            return (false, true);
                        JournalBatch batch = DecodeBatch(frame.AsSpan(FramePrefixBytes, length), number, firstSequence, clock, splitTimeline ? routeClock : null, recordsSteps);
                        lastBatchOffset = validLength;
                        lastBatchStartClock = clock;
                        lastBatchStartRouteClock = routeClock;
                        validLength = current.Position;
                        number++;
                        firstSequence += batch.Inputs.Length;
                        clock = batch.ClockTime;
                        routeClock = batch.EndRouteClock;
                        if (!await visitBatch(batch, lastBatchStartClock, recordsSteps, frame.AsMemory(0, length + FrameOverhead)).ConfigureAwait(false))
                            return (true, false);
                        previousChecksum = Convert.ToHexString(frame.AsSpan(FramePrefixBytes + length, SHA256.HashSizeInBytes));
                    }
                    return (false, false);
                }
            }
        }

        internal static int PlaybackFrameBufferSize => MaxStepBatchBytes + FrameOverhead;

        internal static ValueTask<JournalBatch> ReadPlaybackBatchAsync(FileStream source, byte[] frame, double previousClock, bool recordsSteps, CancellationToken cancellationToken)
            => ReadPlaybackBatchAsync(source, frame, previousClock, null, recordsSteps, cancellationToken);

        internal static async ValueTask<JournalBatch> ReadPlaybackBatchAsync(FileStream source, byte[] frame, double previousClock, double? previousRouteClock, bool recordsSteps, CancellationToken cancellationToken)
        {
            int length = await ReadFrameAsync(source, frame, recordsSteps ? BatchHeaderBytes + sizeof(int) : BatchHeaderBytes,
                recordsSteps ? MaxStepBatchBytes : MaxBatchBytes, false, cancellationToken).ConfigureAwait(false);
            if (length == 0)
                throw new InvalidDataException("The validated playback spool contains an incomplete frame.");
            ReadOnlySpan<byte> payload = frame.AsSpan(FramePrefixBytes, length);
            return DecodeBatch(payload, BinaryPrimitives.ReadInt64LittleEndian(payload), BinaryPrimitives.ReadInt64LittleEndian(payload[sizeof(long)..]),
                previousClock, previousRouteClock, recordsSteps);
        }

        private static JournalBatch DecodeBatch(ReadOnlySpan<byte> payload, long number, long firstSequence, double previousClock, double? previousRouteClock, bool recordsSteps)
        {
            if (payload.Length < BatchHeaderBytes || number == long.MaxValue || BinaryPrimitives.ReadInt64LittleEndian(payload) != number || BinaryPrimitives.ReadInt64LittleEndian(payload[sizeof(long)..]) != firstSequence)
                throw new InvalidDataException("Invalid journal batch identity or input sequence.");
            if (previousRouteClock.HasValue && !recordsSteps)
                throw new InvalidDataException("A split-clock journal requires step recording.");

            double clock = BinaryPrimitives.ReadDoubleLittleEndian(payload[(2 * sizeof(long))..]);
            ValidateHorizon(clock, previousClock);
            double startRouteClock = previousRouteClock ?? previousClock;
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
            double endRouteClock = recordsSteps ? ValidateStepTimeline(previousClock, previousRouteClock, clock, inputs, steps, inputStepPositions) : clock;
            // These arrays are owned by the decoder and are no longer mutated after validation.
            return new JournalBatch
            {
                Number = number,
                FirstSequence = firstSequence,
                ClockTime = clock,
                StartRouteClock = startRouteClock,
                EndRouteClock = endRouteClock,
                SplitTimeline = previousRouteClock.HasValue,
                Inputs = ImmutableCollectionsMarshal.AsImmutableArray(inputs),
                Steps = ImmutableCollectionsMarshal.AsImmutableArray(steps),
                InputStepPositions = ImmutableCollectionsMarshal.AsImmutableArray(inputStepPositions),
            };
        }

        private static double ValidateStepTimeline(double clock, double? previousRouteClock, double horizon, IReadOnlyList<IJournalInput> inputs,
            IReadOnlyList<double> steps, IReadOnlyList<int> inputStepPositions)
        {
            if (steps.Count > MaxStepsPerBatch || inputStepPositions.Count != inputs.Count)
                throw new InvalidDataException("Journal batch has too many steps or a mismatched input position count.");

            double routeClock = previousRouteClock ?? clock;
            if (!double.IsFinite(routeClock))
                throw new InvalidDataException("Journal start route clock must be finite.");

            int inputIndex = 0;
            for (int position = 0; position <= steps.Count; position++)
            {
                bool sawDraw = false;
                while (inputIndex < inputs.Count && inputStepPositions[inputIndex] == position)
                {
                    IJournalInput input = inputs[inputIndex++];
                    if (input == null || input.ClockTime != routeClock)
                        throw new InvalidDataException("Journal input clock must match the route clock at its step position.");
                    if (input is JournalSlipperyTrackDraw draw)
                    {
                        if (position == steps.Count || !draw.PayloadValid())
                            throw new InvalidDataException("A slippery-track draw must be paired with a native journal step.");
                        sawDraw = true;
                    }
                    else if (sawDraw)
                    {
                        throw new InvalidDataException("Slippery-track draws must follow all other inputs at their native step.");
                    }
                    if (input is RouteClockShiftInput shift)
                    {
                        if (!previousRouteClock.HasValue || !shift.PayloadValid())
                            throw new InvalidDataException("Invalid journal route clock shift.");
                        routeClock = shift.AfterClock;
                    }
                }
                if (position == steps.Count)
                    break;

                double duration = steps[position];
                if (!double.IsFinite(duration) || duration < 0)
                    throw new InvalidDataException("Journal step durations must be finite and nonnegative.");
                clock += duration;
                routeClock += duration;
                if (!double.IsFinite(clock) || !double.IsFinite(routeClock))
                    throw new InvalidDataException("Accumulated journal step clocks must be finite.");
            }

            if (inputIndex != inputs.Count)
                throw new InvalidDataException("Journal input step positions must be ordered and within the batch.");
            if (clock != horizon)
                throw new InvalidDataException("Journal step durations must reach the exact commit clock.");
            return routeClock;
        }

        private static void ValidateHorizon(double clock, double previousClock)
        {
            if (!double.IsFinite(clock) || !double.IsFinite(previousClock) || clock < previousClock)
                throw new InvalidDataException("Journal commit clocks must be finite and nondecreasing.");
        }

        private static void ValidateInputClock(IJournalInput input, double previousClock, double horizon)
        {
            if (input == null || input is RouteClockShiftInput or JournalSlipperyTrackDraw || !double.IsFinite(input.ClockTime) || input.ClockTime < previousClock || input.ClockTime > horizon)
                throw new InvalidDataException("Journal input is missing or outside its ordered commit boundary.");
        }

        private static void SealFrame(Span<byte> frame, bool recordsStepsHeader)
            => SealFrame(frame, recordsStepsHeader, false);

        private static void SealFrame(Span<byte> frame, bool recordsStepsHeader, bool splitTimelineHeader)
        {
            int length = frame.Length - FrameOverhead;
            // Split headers reserve a second negative-length range, beyond the original step-header size limit.
            int storedLength = splitTimelineHeader ? ~(MaxHeaderBytes + length) : recordsStepsHeader ? ~length : length;
            BinaryPrimitives.WriteInt32LittleEndian(frame, storedLength);
            BinaryPrimitives.WriteInt32LittleEndian(frame[sizeof(int)..], ~storedLength);
            // Bind the discriminator to the checksum without changing legacy frames.
            int checksumStart = recordsStepsHeader ? 0 : FramePrefixBytes;
            _ = SHA256.HashData(frame[checksumStart..^SHA256.HashSizeInBytes], frame[^SHA256.HashSizeInBytes..]);
        }

        private static int HeaderPayloadLength(int storedLength)
            => storedLength < ~MaxHeaderBytes ? ~storedLength - MaxHeaderBytes : storedLength < 0 ? ~storedLength : storedLength;

        private static async ValueTask<int> ReadFrameAsync(FileStream source, byte[] frame, int minLength, int maxLength,
            bool headerFrame, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length - source.Position < FramePrefixBytes)
                return 0;

            await source.ReadExactlyAsync(frame.AsMemory(0, FramePrefixBytes), cancellationToken).ConfigureAwait(false);
            int storedLength = BinaryPrimitives.ReadInt32LittleEndian(frame);
            bool recordsStepsHeader = headerFrame && storedLength < 0;
            int length = headerFrame ? HeaderPayloadLength(storedLength) : storedLength;
            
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
