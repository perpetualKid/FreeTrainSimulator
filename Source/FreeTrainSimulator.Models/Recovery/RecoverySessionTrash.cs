using System;
using System.Collections.Immutable;
using System.IO;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>Moves whole managed recovery sessions without changing their identity or artifacts.</summary>
    public static class RecoverySessionTrash
    {
        public static string TrashFolder(string recoveryFolder) => Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(recoveryFolder))), "Recovery Trash");

        public static ImmutableArray<RecoveryCandidate> DiscoverDeletedSessions(string recoveryFolder)
        {
            string folder = TrashFolder(recoveryFolder);
            try
            {
                RequirePlainDirectory(folder);
                return RecoveryCatalog.DiscoverTimelineCandidates(folder);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return [];
            }
        }

        /// <summary>Prevents an active desktop writer or another move from relocating the session.</summary>
        /// <remarks>The lock file stays outside the session. Ownership is the open handle, not the file's existence.</remarks>
        public static FileStream AcquireSessionLease(string recoveryFolder, Guid sessionId) => OpenSessionLease(recoveryFolder, sessionId, readOnly: false);

        /// <summary>Keeps the session at its managed path while a reader may open several artifacts by name.</summary>
        public static FileStream AcquireSessionReadLease(string recoveryFolder, Guid sessionId) => OpenSessionLease(recoveryFolder, sessionId, readOnly: true);

        private static FileStream OpenSessionLease(string recoveryFolder, Guid sessionId, bool readOnly)
        {
            if (sessionId == Guid.Empty)
                throw new ArgumentException("A recovery session must have an identity.", nameof(sessionId));

            if (!readOnly)
                Directory.CreateDirectory(recoveryFolder);

            RequirePlainDirectory(recoveryFolder);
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
                    // The session is currently leased by another process.
                }
            }
        }

        private static string SessionLeasePath(string recoveryFolder, Guid sessionId) => Path.Combine(recoveryFolder, $"{sessionId:N}.lock");

        public static void MoveToTrash(string recoveryFolder, string sessionName) => MoveSession(recoveryFolder, sessionName, restore: false);

        public static void RestoreFromTrash(string recoveryFolder, string sessionName) => MoveSession(recoveryFolder, sessionName, restore: true);

        private static void MoveSession(string recoveryFolder, string sessionName, bool restore)
        {
            if (sessionName?.Length != 32 || !Guid.TryParseExact(sessionName, "N", out Guid sessionId) || sessionId == Guid.Empty)
                throw new ArgumentException("A managed recovery directory must be named with its session ID.", nameof(sessionName));

            string trashFolder = TrashFolder(recoveryFolder);
            using (AcquireSessionLease(recoveryFolder, sessionId))
            {
                string sourceRoot = restore ? trashFolder : recoveryFolder;
                string destinationRoot = restore ? recoveryFolder : trashFolder;
                RequirePlainDirectory(sourceRoot);
                string source = Path.Combine(sourceRoot, sessionName);
                RequirePlainDirectory(source);
                if (!File.Exists(Path.Combine(source, "0001.journal")) || !File.Exists(Path.Combine(source, "0001.baseline")))
                    throw new InvalidDataException("The selected folder does not contain a recovery origin.");

                foreach (string entry in Directory.EnumerateFileSystemEntries(source))
                {
                    if ((File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                        throw new InvalidDataException($"Unexpected directory or reparse point in recovery session: '{entry}'.");
                    using (File.Open(entry, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                    }
                }

                Directory.CreateDirectory(destinationRoot);
                RequirePlainDirectory(destinationRoot);
                string destination = Path.Combine(destinationRoot, sessionName);
                if (Path.Exists(destination))
                    throw new IOException($"A recovery session already exists at '{destination}'.");
                // On Windows a directory with open children cannot be renamed. No copy, merge, or overwrite fallback.
                Directory.Move(source, destination);
            }
        }

        private static void RequirePlainDirectory(string path)
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new InvalidDataException($"Not a plain recovery directory: '{path}'.");
        }
    }
}