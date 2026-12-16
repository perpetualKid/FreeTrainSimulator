using System;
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
        private static readonly byte[] signature = "FTSINT01"u8.ToArray();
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
            signature, JournalSnapshotFile.Freeze(this), true, CancellationToken.None);

        internal static Task<JournalInterimCheckpoint> ReadAsync(string path, CancellationToken token) =>
            JournalSnapshotFile.ReadAsync<JournalInterimCheckpoint>(path, signature, token);
    }
}