using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Discovers pinned save files without moving them or reading their contents.</summary>
    public static partial class SaveFileResolver
    {
        internal const string DedicatedFolderName = "Saves";

        public static string GetSessionSaveFolder(string userDataFolder, Guid sessionId)
        {
            return sessionId == Guid.Empty
                ? throw new ArgumentException("A driving session must have a nonempty ID.", nameof(sessionId))
                : Path.Combine(Path.GetFullPath(userDataFolder), DedicatedFolderName, sessionId.ToString("N"));
        }

        /// <summary>Resolves an explicit save path, a bare name, or the latest save when the name is empty.</summary>
        public static string ResolveLaunchSave(string userDataFolder, string fileName, bool includeDedicatedFolder)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
            if (string.IsNullOrEmpty(fileName))
            {
                return EnumerateSaveFiles(root, string.Empty, includeDedicatedFolder)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .ThenBy(path => !string.Equals(Path.GetDirectoryName(path), root, StringComparison.OrdinalIgnoreCase))
                    .ThenBy(Path.GetFileName, StringComparer.Ordinal)
                    .ThenBy(path => path, StringComparer.Ordinal)
                    .FirstOrDefault() ?? throw new FileNotFoundException($"No activity save file '*{FileNameExtensions.SaveFile}' found under '{root}'.");
            }

            string name = fileName.EndsWith(FileNameExtensions.SaveFile, StringComparison.OrdinalIgnoreCase) ? fileName : fileName + FileNameExtensions.SaveFile;
            string path = Path.Combine(root, name);
            if (!includeDedicatedFolder || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) || File.Exists(path))
                return path;

            string dedicatedPath = Path.Combine(root, DedicatedFolderName, name);
            if (File.Exists(dedicatedPath))
                return dedicatedPath;

            string[] matches = EnumerateSessionFolders(Path.GetDirectoryName(dedicatedPath)).Select(folder => Path.Combine(folder, name)).Where(File.Exists).Take(2).ToArray();
            return matches.Length switch
            {
                0 => path,
                1 => matches[0],
                _ => throw new InvalidDataException($"More than one driving session contains '{name}'. Specify the save path."),
            };
        }

        /// <summary>Finds a manual checkpoint beside its replay, or a unique legacy candidate for a session save. The caller validates the snapshot.</summary>
        public static string ResolveManualReplayCheckpoint(string selectedSavePath, string markerFileStem, string userDataFolder)
        {
            if (string.IsNullOrEmpty(markerFileStem) || markerFileStem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;

            string folder = Path.GetDirectoryName(Path.GetFullPath(selectedSavePath));
            string name = markerFileStem + FileNameExtensions.SaveFile;
            string beside = Path.Combine(folder, name);
            if (File.Exists(beside))
                return beside;

            string root = Path.GetFullPath(userDataFolder);
            string dedicated = Path.Combine(root, DedicatedFolderName);
            if (!IsSessionSaveFolder(folder, dedicated))
                return null;

            string legacyRoot = Path.Combine(root, name);
            string legacyDedicated = Path.Combine(dedicated, name);
            bool rootExists = File.Exists(legacyRoot);
            bool dedicatedExists = File.Exists(legacyDedicated);
            return rootExists == dedicatedExists ? null : rootExists ? legacyRoot : legacyDedicated;
        }

        /// <summary>Enumerates marker links in managed save folders, or only beside an explicitly selected external save.</summary>
        public static IEnumerable<string> EnumeratePreviousSaveLinks(string selectedSavePath, string userDataFolder)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(selectedSavePath));
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
            foreach (string linkPath in EnumerateTimelineLinks(folder, includeDedicatedFolder: false))
                yield return linkPath;

            string dedicatedFolder = Path.Combine(root, DedicatedFolderName);
            bool flat = string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) || string.Equals(folder, dedicatedFolder, StringComparison.OrdinalIgnoreCase);
            if (!flat && !IsSessionSaveFolder(folder, dedicatedFolder))
                yield break;

            string pattern = "*" + FileNameExtensions.TimelineFile;
            foreach (string legacy in new[] { root, dedicatedFolder })
            {
                if (string.Equals(folder, legacy, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (string linkPath in EnumerateOptionalFolder(legacy, pattern))
                    yield return linkPath;
            }
            if (flat)
            {
                foreach (string session in EnumerateSessionFolders(dedicatedFolder))
                {
                    foreach (string linkPath in EnumerateOptionalFolder(session, pattern))
                        yield return linkPath;
                }
            }
        }

        /// <summary>Enumerates matching saves by path, retaining same-stem files in different directories.</summary>
        public static IEnumerable<string> EnumerateSaveFiles(string userDataFolder, string activityPrefix, bool includeDedicatedFolder)
        {
            ArgumentNullException.ThrowIfNull(activityPrefix);
            return EnumerateFiles(userDataFolder, activityPrefix + "*" + FileNameExtensions.SaveFile, includeDedicatedFolder);
        }

        /// <summary>Finds candidate imported save paths without relying on their archive filenames.</summary>
        public static IEnumerable<string> EnumerateMappedSaveFiles(string userDataFolder) =>
            EnumerateFiles(userDataFolder, "*" + ImportedSaveFolder.Extension, includeDedicatedFolder: true).Select(path => Path.ChangeExtension(path, FileNameExtensions.SaveFile)).Where(File.Exists);

        internal static IEnumerable<string> EnumerateTimelineLinks(string userDataFolder, bool includeDedicatedFolder) => EnumerateFiles(userDataFolder, "*" + FileNameExtensions.TimelineFile, includeDedicatedFolder);

        private static IEnumerable<string> EnumerateFiles(string userDataFolder, string pattern, bool includeDedicatedFolder)
        {
            string root = Path.GetFullPath(userDataFolder);
            if (Directory.Exists(root))
            {
                foreach (string path in Directory.EnumerateFiles(root, pattern))
                    yield return path;
            }

            if (includeDedicatedFolder)
            {
                string dedicatedFolder = Path.Combine(root, DedicatedFolderName);
                foreach (string path in EnumerateOptionalFolder(dedicatedFolder, pattern))
                    yield return path;
                foreach (string sessionFolder in EnumerateSessionFolders(dedicatedFolder))
                {
                    foreach (string path in EnumerateOptionalFolder(sessionFolder, pattern))
                        yield return path;
                }
            }
        }

        private static bool IsSessionSaveFolder(string folder, string dedicatedFolder) =>
            string.Equals(Path.GetDirectoryName(folder), dedicatedFolder, StringComparison.OrdinalIgnoreCase)&& Guid.TryParseExact(Path.GetFileName(folder), "N", out Guid id) && id != Guid.Empty;

        private static IEnumerable<string> EnumerateSessionFolders(string dedicatedFolder)
        {
            if (!Directory.Exists(dedicatedFolder))
                return [];

            try
            {
                return Directory.GetDirectories(dedicatedFolder, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                    .Where(folder => IsSessionSaveFolder(folder, dedicatedFolder));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogOptionalFolderSearchFailure(ApplicationSession.GetLogger(typeof(SaveFileResolver)), dedicatedFolder, error.Message);
                return [];
            }
        }

        private static string[] EnumerateOptionalFolder(string folder, string pattern)
        {
            if (!Directory.Exists(folder))
                return [];
            try
            {
                return Directory.GetFiles(folder, pattern);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogOptionalFolderSearchFailure(ApplicationSession.GetLogger(typeof(SaveFileResolver)), folder, error.Message);
                return [];
            }
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not search optional save folder '{Folder}': {ErrorMessage}")]
        private static partial void LogOptionalFolderSearchFailure(ILogger logger, string folder, string errorMessage);
    }
}