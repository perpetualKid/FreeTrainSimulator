using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Info;

using MemoryPack;

using NuGet.Versioning;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>Single writer for a new journal. The caller owns the exclusive asynchronous file stream.</summary>
    internal sealed class ReplayJournalFile
    {
        internal const int MaxInputsPerBatch = 1024;
        private const int MaxInputBytes = 256;
        private const int MaxHeaderBytes = 4096;
        private const int BatchHeaderBytes = 2 * sizeof(long) + sizeof(double) + sizeof(int);
        private const int MaxBatchBytes = BatchHeaderBytes + MaxInputsPerBatch * (sizeof(int) + MaxInputBytes);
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

        internal ReplayJournalHeader Header { get; }
        internal long NextBatchNumber => nextBatch;

        private ReplayJournalFile(FileStream stream, ReplayJournalHeader header)
        {
            this.stream = stream;
            Header = header;
            committedClock = header.ClockTime;
            acknowledgedOffset = stream.Position;
        }

        internal static Task<ReplayJournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock, CancellationToken cancellationToken)
            => CreateAsync(stream, sessionId, baselineId, baselineClock, null, cancellationToken);

        internal static async Task<ReplayJournalFile> CreateAsync(FileStream stream, Guid sessionId, Guid baselineId, double baselineClock,
            ReplayJournalPredecessor predecessor, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream);
            cancellationToken.ThrowIfCancellationRequested();
            if (!stream.CanWrite || !stream.CanSeek || !stream.IsAsync || stream.Position != 0 || stream.Length != 0)
                throw new ArgumentException("Journal creation requires an empty, exclusive asynchronous file.", nameof(stream));

            ReplayJournalHeader header = new ReplayJournalHeader(VersionInfo.Version, sessionId, baselineId, baselineClock, predecessor);
            byte[] encodedHeader = MemoryPackSerializer.Serialize(header);
            
            if (encodedHeader.Length > MaxHeaderBytes)
                throw new InvalidDataException("Journal header exceeds the supported size.");
            
            byte[] frame = new byte[FrameOverhead + encodedHeader.Length];
            encodedHeader.CopyTo(frame.AsSpan(FramePrefixBytes));
            SealFrame(frame);
            await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
            await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
            return new ReplayJournalFile(stream, header);
        }

        internal ReplayJournalPredecessor GetDrainedBoundary(double clock)
        {
            return HasPendingBatch || clock != committedClock
                ? throw new InvalidOperationException("The journal did not drain through the requested simulation boundary.")
                : new ReplayJournalPredecessor(Header.BaselineId, nextBatch - 1, nextSequence - 1);
        }

        /// <summary>Freezes and appends the next batch; after an I/O failure retry the same bytes before appending again.</summary>
        internal async Task AppendAsync(double clockTime, IReadOnlyList<IReplayJournalInput> inputs, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(inputs);
            EnterWriter(cancellationToken);
            try
            {
                if (!pendingFrame.IsEmpty)
                    throw new InvalidOperationException("Retry the unacknowledged journal batch before appending another.");
                int count = inputs.Count;
                if (count > MaxInputsPerBatch || nextBatch == long.MaxValue || nextSequence > long.MaxValue - count)
                    throw new InvalidDataException("Journal batch exceeds the supported input count or sequence range.");
                pendingFrame = EncodeBatch(clockTime, inputs, count);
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
            await FlushToDiskAsync(stream, cancellationToken).ConfigureAwait(false);
            acknowledgedOffset = stream.Position;
            committedClock = pendingClock;
            nextSequence += pendingCount;
            nextBatch++;
            pendingFrame = default;
        }

        private ReadOnlyMemory<byte> EncodeBatch(double clockTime, IReadOnlyList<IReplayJournalInput> inputs, int count)
        {
            ValidateHorizon(clockTime, committedClock);
            byte[] frame = new byte[FrameOverhead + BatchHeaderBytes + count * (sizeof(int) + MaxInputBytes)];
            Span<byte> payload = frame.AsSpan(FramePrefixBytes);
            BinaryPrimitives.WriteInt64LittleEndian(payload, nextBatch);
            BinaryPrimitives.WriteInt64LittleEndian(payload[sizeof(long)..], nextSequence);
            BinaryPrimitives.WriteDoubleLittleEndian(payload[(2 * sizeof(long))..], clockTime);
            BinaryPrimitives.WriteInt32LittleEndian(payload[(BatchHeaderBytes - sizeof(int))..], count);
            int offset = BatchHeaderBytes;
            double previousClock = committedClock;
            for (int index = 0; index < count; index++)
            {
                IReplayJournalInput input = inputs[index];
                ValidateInputClock(input, previousClock, clockTime);
                previousClock = input.ClockTime;
                (JournalInputKind kind, byte[] encoded) = ReplayJournalPayloadCodec.EncodeInput(input);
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
            SealFrame(result.Span);
            return result;
        }

        /// <summary>Scans an inactive journal without changing it. The visitor must stage data, not apply inputs: later batches may fail validation.</summary>
        internal static async Task<ReplayJournalScan> ScanAsync(string filePath, Action<ReplayJournalBatch> visitBatch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(visitBatch);
            cancellationToken.ThrowIfCancellationRequested();
            using (FileStream source = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                byte[] prefix = new byte[FramePrefixBytes];
                byte[] body = new byte[Math.Max(MaxHeaderBytes, MaxBatchBytes) + SHA256.HashSizeInBytes];
                int headerLength = await ReadFrameAsync(source, prefix, body, 1, MaxHeaderBytes, cancellationToken).ConfigureAwait(false);
                if (headerLength == 0)
                    throw new InvalidDataException("Journal session header is incomplete.");

                ReplayJournalHeader header = ReplayJournalPayloadCodec.Decode<ReplayJournalHeader>(body.AsSpan(0, headerLength));
                if (!NuGetVersion.TryParse(header.Version, out NuGetVersion minimumVersion))
                    throw new InvalidDataException("Journal header does not contain a valid application version.");
                if (VersionInfo.CurrentVersion.CompareTo(minimumVersion) < 0)
                    throw new InvalidDataException($"Journal requires FreeTrainSimulator {minimumVersion.ToNormalizedString()} or newer.");

                long validLength = source.Position;
                long number = 1;
                long firstSequence = 1;
                double clock = header.ClockTime;
                while (source.Position < source.Length)
                {
                    int length = await ReadFrameAsync(source, prefix, body, BatchHeaderBytes, MaxBatchBytes, cancellationToken).ConfigureAwait(false);
                    if (length == 0)
                        return new ReplayJournalScan(header, validLength, true);
                    ReplayJournalBatch batch = DecodeBatch(body.AsSpan(0, length), number, firstSequence, clock);
                    visitBatch(batch);
                    validLength = source.Position;
                    number++;
                    firstSequence += batch.Inputs.Count;
                    clock = batch.ClockTime;
                }
                cancellationToken.ThrowIfCancellationRequested();
                return new ReplayJournalScan(header, validLength, false);
            }
        }

        private static ReplayJournalBatch DecodeBatch(ReadOnlySpan<byte> payload, long number, long firstSequence, double previousClock)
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
            
            IReplayJournalInput[] inputs = new IReplayJournalInput[count];
            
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
                IReplayJournalInput input = tagged
                    ? ReplayJournalPayloadCodec.DecodeInput((JournalInputKind)payload[0], payload[1..length])
                    : ReplayJournalPayloadCodec.Decode<JournalBrakeInput>(payload[..length]);
                ValidateInputClock(input, previousClock, clock);
                previousClock = input.ClockTime;
                inputs[index] = input;
                payload = payload[length..];
            }

            return !payload.IsEmpty
                ? throw new InvalidDataException("Unexpected bytes after the final journal input.")
                : new ReplayJournalBatch(number, firstSequence, clock, inputs);
        }

        private static void ValidateHorizon(double clock, double previousClock)
        {
            if (!double.IsFinite(clock) || clock < previousClock)
                throw new InvalidDataException("Journal commit clocks must be finite and nondecreasing.");
        }

        private static void ValidateInputClock(IReplayJournalInput input, double previousClock, double horizon)
        {
            if (input == null || !double.IsFinite(input.ClockTime) || input.ClockTime < previousClock || input.ClockTime > horizon)
                throw new InvalidDataException("Journal input is missing or outside its ordered commit boundary.");
        }

        private static void SealFrame(Span<byte> frame)
        {
            int length = frame.Length - FrameOverhead;
            BinaryPrimitives.WriteInt32LittleEndian(frame, length);
            BinaryPrimitives.WriteInt32LittleEndian(frame[sizeof(int)..], ~length);
            _ = SHA256.HashData(frame.Slice(FramePrefixBytes, length), frame[^SHA256.HashSizeInBytes..]);
        }

        private static async ValueTask<int> ReadFrameAsync(FileStream source, byte[] prefix, byte[] body, int minLength, int maxLength, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source.Length - source.Position < FramePrefixBytes)
                return 0;

            await source.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
            int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
            
            if (length < minLength || length > maxLength || BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(sizeof(int))) != ~length)
                throw new InvalidDataException("Invalid journal frame length.");
            
            int bodyLength = length + SHA256.HashSizeInBytes;
            
            if (source.Length - source.Position < bodyLength)
                return 0;
            
            await source.ReadExactlyAsync(body.AsMemory(0, bodyLength), cancellationToken).ConfigureAwait(false);
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            _ = SHA256.HashData(body.AsSpan(0, length), hash);
            
            return !hash.SequenceEqual(body.AsSpan(length, SHA256.HashSizeInBytes))
                ? throw new InvalidDataException("Journal frame checksum does not match.")
                : length;
        }

        private static async Task FlushToDiskAsync(FileStream stream, CancellationToken cancellationToken)
        {
            await stream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            cancellationToken.ThrowIfCancellationRequested();
            stream.Flush(flushToDisk: true);
        }
    }
}