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
        private static readonly string[] saveExtensions = [FileNameExtensions.ReplayFile, FileNameExtensions.TimelineFile, FileNameExtensions.JournalReplayFile, 
            ImportedSaveFolder.Extension, FileNameExtensions.TextReport, FileNameExtensions.ImageFile, FileNameExtensions.SaveFile];

        private readonly string userDataFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
        private readonly string deletedSaveFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(deletedSaveFolder));

        public IEnumerable<string> EnumerateDeletedSaves()
        {
            foreach (string group in EnumerateGroups())
            {
                if (File.Exists(Path.Combine(group, Stored)))
                {
                    foreach (string path in Directory.EnumerateFiles(group, "*" + FileNameExtensions.SaveFile))
                        yield return path;
                }
            }
        }

        public void Delete(string savePath)
        {
            string path = Path.GetFullPath(savePath);
            string name = Path.GetFileName(path);
            string parent = Path.GetDirectoryName(path);
            string layout = string.Equals(parent, userDataFolder, StringComparison.OrdinalIgnoreCase) ? RootLayout
                : string.Equals(parent, ActiveFolder(SaveFileResolver.DedicatedFolderName), StringComparison.OrdinalIgnoreCase) ? SaveFileResolver.DedicatedFolderName
                : throw new ArgumentException("The save is outside the managed save directories.", nameof(savePath));

            if (!ValidSaveName(name) || !File.Exists(path))
                throw new FileNotFoundException("The selected save no longer exists.", path);

            using (FileStream storeLock = OpenStoreLock())
            {
                string group = Directory.CreateDirectory(Path.Combine(deletedSaveFolder, layout, Guid.NewGuid().ToString("N"))).FullName;
                string pending = Path.Combine(group, DeletePending);
                string[] extensions = [.. saveExtensions.Where(extension => extension == FileNameExtensions.SaveFile || File.Exists(Path.ChangeExtension(path, extension)))];
                WriteMoveManifest(pending, name, extensions);
                FinishMove(group, layout, pending, name, extensions, restore: false, recover: false);
            }
        }

        public void Restore(string deletedSavePath)
        {
            string path = Path.GetFullPath(deletedSavePath);
            string group = Path.GetDirectoryName(path);
            string bucket = Path.GetDirectoryName(group);
            string layout = Path.GetFileName(bucket);
            if (!ValidGroup(group, layout) || !string.Equals(bucket, Path.Combine(deletedSaveFolder, layout), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The save is outside the managed trash directories.", nameof(deletedSavePath));

            using (FileStream storeLock = OpenStoreLock())
            {
                string stored = Path.Combine(group, Stored);
                (string name, string[] extensions) = ReadMoveManifest(stored);
                if (!string.Equals(name, Path.GetFileName(path), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The stored save does not match its move manifest.");

                CheckRestoreDestination(Path.Combine(ActiveFolder(layout), name));
                string pending = Path.Combine(group, RestorePending);
                File.Move(stored, pending);
                FinishMove(group, layout, pending, name, extensions, restore: true, recover: false);
            }
        }

        public void RecoverInterruptedMoves()
        {
            if (!Directory.Exists(deletedSaveFolder))
                return;
         
            using (FileStream storeLock = OpenStoreLock())
            {
                foreach (string group in EnumerateGroups())
                {
                    foreach (string operation in new[] { DeletePending, RestorePending })
                    {
                        string pending = Path.Combine(group, operation);
                        if (!File.Exists(pending))
                            continue;
                        try
                        {
                            (string name, string[] extensions) = ReadMoveManifest(pending);
                            FinishMove(group, Path.GetFileName(Path.GetDirectoryName(group)), pending, name, extensions, operation == RestorePending, recover: true);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                        {
                            LogInterruptedSaveMove(ApplicationSession.GetLogger(typeof(DeletedSaveStore)), pending, error.Message);
                        }
                    }
                }
            }
        }

        private IEnumerable<string> EnumerateGroups()
        {
            foreach (string layout in new[] { RootLayout, SaveFileResolver.DedicatedFolderName })
            {
                string bucket = Path.Combine(deletedSaveFolder, layout);
                if (!Directory.Exists(bucket))
                    continue;
                foreach (string group in Directory.EnumerateDirectories(bucket))
                {
                    if (ValidGroup(group, layout))
                        yield return group;
                }
            }
        }

        private static bool ValidGroup(string group, string layout) => (layout == RootLayout || layout == SaveFileResolver.DedicatedFolderName) && Guid.TryParseExact(Path.GetFileName(group), "N", out _);

        private string ActiveFolder(string layout) => layout == RootLayout ? userDataFolder : Path.Combine(userDataFolder, layout);

        private FileStream OpenStoreLock()
        {
            Directory.CreateDirectory(deletedSaveFolder);
            return File.Open(Path.Combine(deletedSaveFolder, "store.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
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
                string candidate = Path.ChangeExtension(path, extension);
                if (File.Exists(candidate) || Directory.Exists(candidate))
                    throw new IOException($"A save or companion already exists at '{candidate}'.");
            }
        }

        private void FinishMove(string group, string layout, string pending, string name, string[] extensions, bool restore, bool recover)
        {
            string active = Path.Combine(ActiveFolder(layout), name);
            string trashed = Path.Combine(group, name);
            string sourceSave = restore ? trashed : active;
            string destinationSave = restore ? active : trashed;
            Directory.CreateDirectory(Path.GetDirectoryName(destinationSave));
            if (restore && recover)
            {
                foreach (string extension in saveExtensions.Except(extensions))
                {
                    string candidate = Path.ChangeExtension(destinationSave, extension);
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
                if (File.Exists(source) && !File.Exists(destination) && !Directory.Exists(destination))
                    moves.Add((source, destination));
                else if (!recover || File.Exists(source) || !File.Exists(destination))
                    throw new IOException($"Cannot move '{source}' to '{destination}': files are missing or conflict.");
            }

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