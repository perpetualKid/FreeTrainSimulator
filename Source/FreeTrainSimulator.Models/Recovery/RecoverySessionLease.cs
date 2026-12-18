using System;
using System.IO;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>Coordinates managed recovery session readers with recording and clean-close publication.</summary>
    public static class RecoverySessionLease
    {
        /// <summary>Holds the session exclusively until the writer finishes publishing its artifacts.</summary>
        public static FileStream AcquireSessionLease(string recoveryFolder, Guid sessionId) => OpenSessionLease(recoveryFolder, sessionId, readOnly: false);

        /// <summary>Prevents an exclusive writer from opening the session during a read.</summary>
        public static FileStream AcquireSessionReadLease(string recoveryFolder, Guid sessionId) => OpenSessionLease(recoveryFolder, sessionId, readOnly: true);

        private static FileStream OpenSessionLease(string recoveryFolder, Guid sessionId, bool readOnly)
        {
            if (sessionId == Guid.Empty)
                throw new ArgumentException("A recovery session must have an identity.", nameof(sessionId));

            if (!readOnly)
                Directory.CreateDirectory(recoveryFolder);

            FileAttributes attributes = File.GetAttributes(recoveryFolder);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidDataException($"Not a plain recovery directory: '{recoveryFolder}'.");

            string path = SessionLeasePath(recoveryFolder, sessionId);
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
                ? throw new InvalidDataException("A recovery session lock must not be a reparse point.")
                : readOnly ? File.Open(path, FileMode.OpenOrCreate, FileAccess.Read, FileShare.Read)
                : File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        internal static void RequireUnleasedSession(string sessionFolder)
        {
            if (!Guid.TryParseExact(Path.GetFileName(sessionFolder), "N", out Guid sessionId))
                return;

            string path = SessionLeasePath(Path.GetDirectoryName(sessionFolder), sessionId);
            if (File.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("A recovery session lock must not be a reparse point.");
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    // An exclusive writer lease prevents this open; shared readers do not.
                }
            }
        }

        private static string SessionLeasePath(string recoveryFolder, Guid sessionId) => Path.Combine(recoveryFolder, $"{sessionId:N}.lock");
    }
}