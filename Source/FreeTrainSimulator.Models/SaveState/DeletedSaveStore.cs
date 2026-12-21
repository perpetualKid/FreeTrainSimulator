using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Keeps deleted pinned saves separate from recovery journals and restores them to their original layout.</summary>
    public sealed partial class DeletedSaveStore(string userDataFolder, string deletedSaveFolder)
    {
        private const string DeletePending = "delete.pending";
        private const string RestorePending = "restore.pending";
        private const string Stored = "stored";
        private const string RootLayout = "Root";
        // Sessions/<session-id>/<group-id> stays distinct from the existing Saves/<group-id> layout.
        private const string SessionLayout = "Sessions";
        private static readonly string[] saveExtensions = [FileNameExtensions.ReplayFile, FileNameExtensions.TimelineFile, FileNameExtensions.JournalReplayFile,
            ImportedSaveFolder.Extension, FileNameExtensions.TextReport, FileNameExtensions.ImageFile, FileNameExtensions.SaveFile];

        private readonly string userDataFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
        private readonly string deletedSaveFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(deletedSaveFolder));

        private string DedicatedSaveFolder => Path.Combine(userDataFolder, SaveFileResolver.DedicatedFolderName);

        public IEnumerable<string> EnumerateDeletedSaves()
        {
            foreach ((string group, string _) in EnumerateGroups())
            {
                string stored = Path.Combine(group, Stored);
                if (File.Exists(stored) && !IsReparsePoint(stored))
                {
                    foreach (string path in Directory.EnumerateFiles(group, "*" + FileNameExtensions.SaveFile))
                    {
                        if (ValidSaveName(Path.GetFileName(path)) && !IsReparsePoint(path))
                            yield return path;
                    }
                }
            }
        }

        public void Delete(string savePath)
        {
            string path = Path.GetFullPath(savePath);
            string name = Path.GetFileName(path);
            string parent = Path.GetDirectoryName(path);
            string layout = SamePath(parent, userDataFolder) ? RootLayout
                : SamePath(parent, DedicatedSaveFolder) ? SaveFileResolver.DedicatedFolderName
                : IsSessionFolder(parent, DedicatedSaveFolder) ? Path.Combine(SessionLayout, Path.GetFileName(parent))
                : throw new ArgumentException("The save is outside the managed save directories.", nameof(savePath));

            if (!ValidSaveName(name))
                throw new FileNotFoundException("The selected save no longer exists.", path);
            RequireNoReparsePoints(parent, userDataFolder);
            RequireNotReparsePoint(path);
            if (!File.Exists(path))
                throw new FileNotFoundException("The selected save no longer exists.", path);

            using (FileStream storeLock = OpenStoreLock())
            {
                string[] extensions = [.. saveExtensions.Where(extension =>
                {
                    if (extension == FileNameExtensions.SaveFile)
                        return true;
                    string candidate = Path.ChangeExtension(path, extension);
                    RequireNotReparsePoint(candidate);
                    return File.Exists(candidate);
                })];

                string group = Path.Combine(deletedSaveFolder, layout, Guid.NewGuid().ToString("N"));
                RequireNoReparsePoints(group, deletedSaveFolder);
                Directory.CreateDirectory(group);
                string pending = Path.Combine(group, DeletePending);
                WriteMoveManifest(pending, name, extensions);
                FinishMove(group, parent, pending, name, extensions, restore: false, recover: false);
            }
        }

        public void Restore(string deletedSavePath)
        {
            string path = Path.GetFullPath(deletedSavePath);
            string group = Path.GetDirectoryName(path);
            string activeFolder = GetActiveFolder(group)
                ?? throw new ArgumentException("The save is outside the managed trash directories.", nameof(deletedSavePath));

            using (FileStream storeLock = OpenStoreLock())
            {
                RequireNoReparsePoints(group, deletedSaveFolder);
                string stored = Path.Combine(group, Stored);
                (string name, string[] extensions) = ReadMoveManifest(stored);
                if (!SamePath(name, Path.GetFileName(path)))
                    throw new InvalidDataException("The stored save does not match its move manifest.");

                RequireNoReparsePoints(activeFolder, userDataFolder);
                CheckRestoreDestination(Path.Combine(activeFolder, name));
                string storedSave = Path.Combine(group, name);
                foreach (string extension in extensions)
                    RequireNotReparsePoint(extension == FileNameExtensions.SaveFile ? storedSave : Path.ChangeExtension(storedSave, extension));

                string pending = Path.Combine(group, RestorePending);
                File.Move(stored, pending);
                FinishMove(group, activeFolder, pending, name, extensions, restore: true, recover: false);
            }
        }

        public void RecoverInterruptedMoves()
        {
            if (!Directory.Exists(deletedSaveFolder))
                return;

            using (FileStream storeLock = OpenStoreLock())
            {
                foreach ((string group, string activeFolder) in EnumerateGroups())
                {
                    foreach (string operation in new[] { DeletePending, RestorePending })
                    {
                        string pending = Path.Combine(group, operation);
                        if (!File.Exists(pending))
                            continue;
                        try
                        {
                            (string name, string[] extensions) = ReadMoveManifest(pending);
                            RequireNoReparsePoints(activeFolder, userDataFolder);
                            FinishMove(group, activeFolder, pending, name, extensions, operation == RestorePending, recover: true);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                        {
                            LogInterruptedSaveMove(ApplicationSession.GetLogger(typeof(DeletedSaveStore)), pending, error.Message);
                        }
                    }
                }
            }
        }

        private IEnumerable<(string Group, string ActiveFolder)> EnumerateGroups()
        {
            if (!Directory.Exists(deletedSaveFolder) || IsReparsePoint(deletedSaveFolder))
                yield break;

            foreach (string layout in new[] { RootLayout, SaveFileResolver.DedicatedFolderName })
            {
                string activeFolder = layout == RootLayout ? userDataFolder : DedicatedSaveFolder;
                foreach (string group in EnumerateGuidFolders(Path.Combine(deletedSaveFolder, layout)))
                    yield return (group, activeFolder);
            }

            string sessions = Path.Combine(deletedSaveFolder, SessionLayout);
            foreach (string session in EnumerateGuidFolders(sessions))
            {
                if (!IsSessionFolder(session, sessions))
                    continue;
                string activeFolder = Path.Combine(DedicatedSaveFolder, Path.GetFileName(session));
                foreach (string group in EnumerateGuidFolders(session))
                    yield return (group, activeFolder);
            }
        }

        private string GetActiveFolder(string group)
        {
            if (!IsGuidName(Path.GetFileName(group)))
                return null;

            string bucket = Path.GetDirectoryName(group);
            if (SamePath(bucket, Path.Combine(deletedSaveFolder, RootLayout)))
                return userDataFolder;
            if (SamePath(bucket, Path.Combine(deletedSaveFolder, SaveFileResolver.DedicatedFolderName)))
                return DedicatedSaveFolder;
            return IsSessionFolder(bucket, Path.Combine(deletedSaveFolder, SessionLayout))
                ? Path.Combine(DedicatedSaveFolder, Path.GetFileName(bucket)) : null;
        }

        private static IEnumerable<string> EnumerateGuidFolders(string parent)
        {
            if (!Directory.Exists(parent) || IsReparsePoint(parent))
                yield break;

            foreach (string folder in Directory.EnumerateDirectories(parent))
            {
                if (IsGuidName(Path.GetFileName(folder)) && !IsReparsePoint(folder))
                    yield return folder;
            }
        }

        private static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

        private static bool IsGuidName(string name) => name?.Length == 32 && Guid.TryParseExact(name, "N", out _);

        private static bool IsSessionFolder(string folder, string parent)
        {
            string name = Path.GetFileName(folder);
            return SamePath(Path.GetDirectoryName(folder), parent) && name?.Length == 32 && Guid.TryParseExact(name, "N", out Guid id) && id != Guid.Empty;
        }

        private static bool IsReparsePoint(string path)
        {
            try
            {
                return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                return false;
            }
        }

        private static void RequireNotReparsePoint(string path)
        {
            if (IsReparsePoint(path))
                throw new IOException($"A save move cannot use a reparse point at '{path}'.");
        }

        // Call only after recognizing a path in a managed layout. Check parents before their children.
        private static void RequireNoReparsePoints(string path, string root)
        {
            if (!SamePath(path, root))
                RequireNoReparsePoints(Path.GetDirectoryName(path), root);
            RequireNotReparsePoint(path);
        }

        private FileStream OpenStoreLock()
        {
            RequireNotReparsePoint(deletedSaveFolder);
            Directory.CreateDirectory(deletedSaveFolder);
            string lockPath = Path.Combine(deletedSaveFolder, "store.lock");
            RequireNotReparsePoint(lockPath);
            return File.Open(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }

        private static bool ValidSaveName(string name) => string.Equals(Path.GetExtension(name), FileNameExtensions.SaveFile, StringComparison.OrdinalIgnoreCase)
            && string.Equals(name, Path.GetFileName(name), StringComparison.Ordinal) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        private static void WriteMoveManifest(string pending, string name, string[] extensions)
        {
            string temporary = pending + ".tmp";
            using (FileStream stream = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (StreamWriter writer = new StreamWriter(stream, leaveOpen: true))
                {
                    writer.WriteLine(name);
                    foreach (string extension in extensions)
                        writer.WriteLine(extension);
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, pending);
        }

        private static (string Name, string[] Extensions) ReadMoveManifest(string manifest)
        {
            RequireNotReparsePoint(manifest);
            string[] lines = File.ReadAllLines(manifest);
            if (lines.Length < 2 || !ValidSaveName(lines[0]) || lines[^1] != FileNameExtensions.SaveFile
                || !lines.Skip(1).SequenceEqual(saveExtensions.Where(extension => lines.AsSpan(1).Contains(extension))))
                throw new InvalidDataException("Invalid deleted save move manifest.");
            return (lines[0], lines[1..]);
        }

        private static void CheckRestoreDestination(string path)
        {
            foreach (string extension in saveExtensions)
            {
                string candidate = extension == FileNameExtensions.SaveFile ? path : Path.ChangeExtension(path, extension);
                RequireNotReparsePoint(candidate);
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    throw new IOException($"A save or companion already exists at '{candidate}'.");
            }
        }

        private static void FinishMove(string group, string activeFolder, string pending, string name, string[] extensions, bool restore, bool recover)
        {
            string active = Path.Combine(activeFolder, name);
            string trashed = Path.Combine(group, name);
            string sourceSave = restore ? trashed : active;
            string destinationSave = restore ? active : trashed;
            if (restore && recover)
            {
                foreach (string extension in saveExtensions.Except(extensions))
                {
                    string candidate = Path.ChangeExtension(destinationSave, extension);
                    RequireNotReparsePoint(candidate);
                    if (File.Exists(candidate) || Directory.Exists(candidate))
                        throw new IOException($"A companion already exists at '{candidate}'.");
                }
            }

            // Preflight the whole group. A resumed move may have files on either side, but never both.
            List<(string Source, string Destination)> moves = new List<(string, string)>();
            foreach (string extension in extensions)
            {
                string source = extension == FileNameExtensions.SaveFile ? sourceSave : Path.ChangeExtension(sourceSave, extension);
                string destination = extension == FileNameExtensions.SaveFile ? destinationSave : Path.ChangeExtension(destinationSave, extension);
                RequireNotReparsePoint(source);
                RequireNotReparsePoint(destination);
                if (File.Exists(source) && !File.Exists(destination) && !Directory.Exists(destination))
                    moves.Add((source, destination));
                else if (!recover || File.Exists(source) || !File.Exists(destination))
                    throw new IOException($"Cannot move '{source}' to '{destination}': files are missing or conflict.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationSave));
            int movedCount = 0;
            try
            {
                // Publish the snapshot last so discovery cannot see a partly moved group at the destination.
                foreach ((string source, string destination) in moves)
                {
                    File.Move(source, destination);
                    movedCount++;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                bool rollbackComplete = !recover;
                for (int i = movedCount - 1; !recover && i >= 0; i--)
                {
                    (string source, string destination) = moves[i];
                    try
                    {
                        File.Move(destination, source);
                    }
                    catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException)
                    {
                        LogRollbackFailure(ApplicationSession.GetLogger(typeof(DeletedSaveStore)), destination, source, rollbackError.Message);
                        rollbackComplete = false;
                    }
                }
                if (rollbackComplete)
                {
                    if (restore)
                        File.Move(pending, Path.Combine(group, Stored));
                    else
                        File.Delete(pending);
                }
                throw;
            }

            if (restore)
                File.Delete(pending);
            else
                File.Move(pending, Path.Combine(group, Stored));
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not finish interrupted save move '{PendingPath}': {ErrorMessage}")]
        private static partial void LogInterruptedSaveMove(ILogger logger, string pendingPath, string errorMessage);

        [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Could not roll back save companion '{Destination}' to '{Source}': {ErrorMessage}")]
        private static partial void LogRollbackFailure(ILogger logger, string destination, string source, string errorMessage);
    }
}