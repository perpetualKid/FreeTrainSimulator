using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Orts.Simulation.Commanding.Journaling
{

    internal static class JournalRecoverySnapshotFile
    {
        private static readonly byte[] signature = "FTSREC01"u8.ToArray();

        internal static string ResolvePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return !string.Equals(Path.GetExtension(fullPath), ".recovery", StringComparison.OrdinalIgnoreCase)
                ? throw new ArgumentException("Use a .recovery destination for a journal checkpoint.", nameof(path))
                : fullPath;
        }

        internal static byte[] Freeze(JournalRecoverySnapshot recovery) => JournalSnapshotFile.Freeze(recovery);

        internal static Task PublishAsync(string path, byte[] payload, CancellationToken cancellationToken) =>
            JournalSnapshotFile.PublishAsync(path, signature, payload, true, cancellationToken);

        internal static Task<JournalRecoverySnapshot> ReadAsync(string path, CancellationToken cancellationToken) =>
            JournalSnapshotFile.ReadAsync<JournalRecoverySnapshot>(path, signature, cancellationToken);
    }
}