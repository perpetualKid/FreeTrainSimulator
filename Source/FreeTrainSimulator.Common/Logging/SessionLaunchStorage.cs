using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace FreeTrainSimulator.Common.Logging
{
    internal static class SessionLaunchStorage
    {
        private const string FolderVariable = "FTS_SESSION_FOLDER_NAME";
        private const string ParentVariable = "FTS_PARENT_LAUNCH_ID";
        private const string LaunchReservations = ".launches";

        internal static (Guid Id, string Name, int? ParentLaunchId) SelectSession(string root)
        {
            string name = Environment.GetEnvironmentVariable(FolderVariable);
            string parent = Environment.GetEnvironmentVariable(ParentVariable);
            // Only explicitly configured child launches should inherit the handoff.
            Environment.SetEnvironmentVariable(FolderVariable, null);
            Environment.SetEnvironmentVariable(ParentVariable, null);

            if (name != null || parent != null)
            {
                if (SessionFolderName.TryGetSessionId(name, out Guid id)
                    && int.TryParse(parent, NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) && parentId > 0)
                {
                    string folder = Path.Combine(root, name);
                    if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) == 0
                        && File.Exists(ReservationPath(Path.Combine(folder, LaunchReservations), parentId)))
                        return (id, name, parentId);
                }

                ApplicationSession.ReportStorageFailure("Could not join the parent session; starting a new session", new InvalidDataException("Invalid or missing session handoff."));
            }

            Guid newId = Guid.NewGuid();
            return (newId, SessionFolderName.Create(newId), null);
        }

        internal static void SetChildSession(ProcessStartInfo startInfo, string folderName, int launchId)
        {
            startInfo.Environment[FolderVariable] = folderName;
            startInfo.Environment[ParentVariable] = launchId.ToString(CultureInfo.InvariantCulture);
        }

        internal static int ReserveLaunch(string folder)
        {
            string reservations = Directory.CreateDirectory(Path.Combine(folder, LaunchReservations)).FullName;
            int previous = 0;
            foreach (string path in Directory.EnumerateFiles(reservations))
            {
                if (int.TryParse(Path.GetFileName(path), NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                    previous = Math.Max(previous, id);
            }
            foreach (string path in Directory.EnumerateFiles(folder))
            {
                ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
                int suffixLength = name.EndsWith(".crash.txt", StringComparison.OrdinalIgnoreCase) ? ".crash.txt".Length
                    : name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ? ".log".Length : 0;
                if (suffixLength == 0)
                    continue;

                ReadOnlySpan<char> stem = name[..^suffixLength];
                int separator = stem.LastIndexOf('-');
                if (separator >= 0 && int.TryParse(stem[(separator + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int id))
                    previous = Math.Max(previous, id);
            }

            while (previous < int.MaxValue)
            {
                int next = ++previous;
                string path = ReservationPath(reservations, next);
                try
                {
                    using (FileStream reservation = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                    {
                        return next;
                    }
                }
                catch (IOException) when (File.Exists(path))
                {
                    // Another process reserved this number after enumeration.
                }
            }

            throw new IOException("No launch numbers remain in this session.");
        }

        private static string ReservationPath(string folder, int number) => Path.Combine(folder, number.ToString("D3", CultureInfo.InvariantCulture));
    }
}