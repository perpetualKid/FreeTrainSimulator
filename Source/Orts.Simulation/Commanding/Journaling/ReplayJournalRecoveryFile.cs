using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Orts.Simulation.Commanding.Journaling
{

    internal static class ReplayJournalRecoveryFile
    {
        private static readonly byte[] signature = "FTSREC01"u8.ToArray();

        internal static string ResolvePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return !string.Equals(Path.GetExtension(fullPath), ".recovery", StringComparison.OrdinalIgnoreCase)
                ? throw new ArgumentException("Use a .recovery destination for a journal checkpoint.", nameof(path))
                : fullPath;
        }

        internal static byte[] Freeze(ReplayJournalRecovery recovery) => ReplayJournalSnapshotFile.Freeze(recovery);

        internal static Task PublishAsync(string path, byte[] payload, CancellationToken cancellationToken) =>
            ReplayJournalSnapshotFile.PublishAsync(path, signature, payload, true, cancellationToken);

        internal static Task<ReplayJournalRecovery> ReadAsync(string path, CancellationToken cancellationToken) =>
            ReplayJournalSnapshotFile.ReadAsync<ReplayJournalRecovery>(path, signature, cancellationToken);
    }
}