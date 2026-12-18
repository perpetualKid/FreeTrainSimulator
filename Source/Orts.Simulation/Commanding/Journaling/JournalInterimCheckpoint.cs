using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable]
    internal sealed partial record JournalInterimCheckpoint
    {
        private static ReadOnlySpan<byte> Signature => "FTSINT02"u8;
        internal const int SlotCount = 2;

        public required long Batch { get; init; }
        public required ImmutableArray<byte> PrefixDigest { get; init; }
        public required ImmutableArray<byte> Snapshot { get; init; }

        internal JournalSegmentBaseline ReadBaseline()
        {
            JournalSegmentBaseline baseline = null;
            if (Snapshot.IsDefaultOrEmpty || MemoryPackSerializer.Deserialize(Snapshot.AsSpan(), ref baseline) != Snapshot.Length || baseline == null)
                throw new System.IO.InvalidDataException("Invalid interim checkpoint snapshot.");
            baseline.ValidateCheckpointState();
            return baseline;
        }

        internal static string SlotPath(string journalPath, int slot) => journalPath + $".interim{slot}";

        internal static async Task<byte[]> HashBaselineAsync(string path, CancellationToken token)
        {
            FileStream stream = File.OpenRead(path);
            await using (stream.ConfigureAwait(false))
                return await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
        }

        internal static byte[] ExtendDigest(byte[] previous, ReadOnlySpan<byte> frameDigest)
        {
            Span<byte> input = stackalloc byte[2 * SHA256.HashSizeInBytes];
            previous.CopyTo(input);
            frameDigest.CopyTo(input[SHA256.HashSizeInBytes..]);
            return SHA256.HashData(input);
        }

        internal Task PublishAsync(string journalPath, int slot) => JournalSnapshotFile.PublishAsync(SlotPath(journalPath, slot),
            EncodeHeader(Batch, PrefixDigest.AsSpan()), JournalSnapshotFile.Freeze(this), true, CancellationToken.None);

        internal static async Task<(long Batch, ImmutableArray<byte> PrefixDigest)> ReadHeaderAsync(string path, CancellationToken token)
        {
            FileStream stream = File.OpenRead(path);
            await using (stream.ConfigureAwait(false))
            {
                byte[] header = new byte[Signature.Length + sizeof(long) + SHA256.HashSizeInBytes];
                await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
                if (!Signature.SequenceEqual(header.AsSpan(0, Signature.Length)))
                    throw new InvalidDataException("Unknown interim checkpoint format or version.");
                long batch = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(Signature.Length));
                if (batch <= 0)
                    throw new InvalidDataException("Invalid interim checkpoint batch.");
                return (batch, ImmutableArray.Create(header, Signature.Length + sizeof(long), SHA256.HashSizeInBytes));
            }
        }

        internal static Task<JournalInterimCheckpoint> ReadBoundAsync(string path, long batch, ImmutableArray<byte> prefixDigest, CancellationToken token) =>
            JournalSnapshotFile.ReadAsync<JournalInterimCheckpoint>(path, EncodeHeader(batch, prefixDigest.AsSpan()), token);

        private static byte[] EncodeHeader(long batch, ReadOnlySpan<byte> prefixDigest)
        {
            if (batch <= 0 || prefixDigest.Length != SHA256.HashSizeInBytes)
                throw new InvalidDataException("Invalid interim checkpoint anchor.");
            byte[] header = new byte[Signature.Length + sizeof(long) + SHA256.HashSizeInBytes];
            Signature.CopyTo(header);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(Signature.Length), batch);
            prefixDigest.CopyTo(header.AsSpan(Signature.Length + sizeof(long)));
            return header;
        }
    }
}