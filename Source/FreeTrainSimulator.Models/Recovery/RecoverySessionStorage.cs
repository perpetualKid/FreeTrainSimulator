using System;
using System.Collections.Generic;
using System.IO;

using FreeTrainSimulator.Common.Logging;

namespace FreeTrainSimulator.Models.Recovery
{
    public static class RecoverySessionStorage
    {
        private static readonly EnumerationOptions directoryOptions = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = true,
        };

        internal static IEnumerable<string> EnumerateSessionFolders(string root)
        {
            foreach (string folder in Directory.EnumerateDirectories(root, "*", directoryOptions))
            {
                string name = Path.GetFileName(folder);
                if (Guid.TryParseExact(name, "N", out Guid id) && id != Guid.Empty)
                    yield return folder;
                else if (SessionFolderName.TryGetSessionId(name, out _))
                {
                    foreach (string run in ReadSharedRunFolders(folder))
                    {
                        if (Guid.TryParseExact(Path.GetFileName(run), "N", out id) && id != Guid.Empty)
                            yield return run;
                    }
                }
            }
        }

        private static string[] ReadSharedRunFolders(string folder)
        {
            try
            {
                return Directory.GetDirectories(folder, "*", directoryOptions);
            }
            catch (DirectoryNotFoundException)
            {
                // Removing a shared group during enumeration must not hide unrelated runs.
                return [];
            }
        }

        /// <summary>Resolves an existing run, or returns the original flat path if it is unavailable.</summary>
        public static string ResolveSessionFolder(string root, Guid runId)
        {
            string name = runId.ToString("N");
            string flat = Path.Combine(root, name);
            if (Directory.Exists(flat) || !Directory.Exists(root))
                return flat;

            foreach (string group in Directory.EnumerateDirectories(root, "*", directoryOptions))
            {
                if (!SessionFolderName.TryGetSessionId(Path.GetFileName(group), out _))
                    continue;

                string candidate = Path.Combine(group, name);
                if (Directory.Exists(candidate) && (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) == 0)
                    return candidate;
            }
            return flat;
        }

        /// <summary>Checks whether the run path belongs to the managed flat or shared session layout.</summary>
        public static bool IsManagedSessionFolder(string root, string folder)
        {
            string parent = Path.GetDirectoryName(folder);
            return string.Equals(parent, root, StringComparison.OrdinalIgnoreCase)
                || (SessionFolderName.TryGetSessionId(Path.GetFileName(parent), out _)
                    && string.Equals(Path.GetDirectoryName(parent), root, StringComparison.OrdinalIgnoreCase));
        }
    }
}