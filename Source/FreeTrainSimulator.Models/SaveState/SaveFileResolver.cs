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
                    .FirstOrDefault() ?? throw new FileNotFoundException($"No activity save file '*{FileNameExtensions.SaveFile}' found under '{root}'.");
            }

            string name = fileName.EndsWith(FileNameExtensions.SaveFile, StringComparison.OrdinalIgnoreCase) ? fileName : fileName + FileNameExtensions.SaveFile;
            string path = Path.Combine(root, name);
            if (!includeDedicatedFolder || !string.Equals(Path.GetFileName(name), name, StringComparison.Ordinal) || File.Exists(path))
                return path;

            string dedicatedPath = Path.Combine(root, DedicatedFolderName, name);
            return File.Exists(dedicatedPath) ? dedicatedPath : path;
        }

        /// <summary>Manual replay markers name a file stem, not a save identity. Resolve them only beside the selected replay.</summary>
        public static string ResolveManualReplayCheckpoint(string selectedSavePath, string markerFileStem) =>
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(selectedSavePath)), markerFileStem + FileNameExtensions.SaveFile);

        /// <summary>Enumerates marker links in both managed layouts, or only beside an explicitly selected external save.</summary>
        public static IEnumerable<string> EnumeratePreviousSaveLinks(string selectedSavePath, string userDataFolder)
        {
            string folder = Path.GetDirectoryName(Path.GetFullPath(selectedSavePath));
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(userDataFolder));
            foreach (string linkPath in EnumerateTimelineLinks(folder, includeDedicatedFolder: false))
                yield return linkPath;

            string dedicatedFolder = Path.Combine(root, DedicatedFolderName);
            string sibling = string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) ? dedicatedFolder
                : string.Equals(folder, dedicatedFolder, StringComparison.OrdinalIgnoreCase) ? root : null;
            if (sibling != null)
            {
                foreach (string linkPath in EnumerateOptionalFolder(sibling, "*" + FileNameExtensions.TimelineFile))
                    yield return linkPath;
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
            EnumerateFiles(userDataFolder, "*" + ImportedSaveFolder.Extension, includeDedicatedFolder: true)
                .Select(path => Path.ChangeExtension(path, FileNameExtensions.SaveFile)).Where(File.Exists);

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
                foreach (string path in EnumerateOptionalFolder(Path.Combine(root, DedicatedFolderName), pattern))
                    yield return path;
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