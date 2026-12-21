using System.IO;

namespace FreeTrainSimulator.Common.Logging
{
    public static class ActivityTestReports
    {
        public static string LogPath(ApplicationSession session) => session?.LaunchId > 0 ? Path.Combine(session.Folder, "TestingLog.txt") : null;

        public static string SummaryPath(ApplicationSession session) => session?.LaunchId > 0 ? Path.Combine(session.Folder, "TestingSummary.csv") : null;

        public static StreamWriter OpenSummaryForAppend(string path)
        {
            StreamWriter writer = File.AppendText(path);
            try
            {
                if (writer.BaseStream.Position == 0)
                {
                    writer.WriteLine("Route, Activity, Passed, Errors, Warnings, Infos, Load Time, FPS");
                    writer.Flush();
                }
                return writer;
            }
            catch
            {
                writer.Dispose();
                throw;
            }
        }

        public static void AppendLaunchDiagnostics(ApplicationSession session)
        {
            string destinationPath = LogPath(session);
            if (destinationPath == null || (session.LogPath == null && session.CrashPath == null))
                return;

            using (FileStream destination = new FileStream(destinationPath, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                if (session.LogPath != null)
                {
                    using (FileStream source = new FileStream(session.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        source.CopyTo(destination);
                }
                if (session.CrashPath != null)
                {
                    using (FileStream crash = File.OpenRead(session.CrashPath))
                        crash.CopyTo(destination);
                }
            }
        }
    }
}