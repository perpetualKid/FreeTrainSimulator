using System;
using System.CommandLine;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Launch;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Native;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using GetText;

using Orts.ActivityRunner.Processes;
using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.Debugging;
using Orts.Simulation.Commanding;

[assembly: CLSCompliant(false)]

namespace Orts.ActivityRunner
{
    internal static class Program
    {
        public static Viewer Viewer;
        public static SoundDebugForm SoundDebugForm;

        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        private static Task Main(string[] args) => ApplicationSession.RunAsync(() => RunAsync(args));

        private static async Task RunAsync(string[] args)
        {
            if (args.Length == 3 && args[0] == ActivityRunnerLaunchArguments.ExportSavePackCommand)
            {
                try
                {
                    await CommandLog.ExportCheckpointSavePackAsync(args[1], args[2], RuntimeInfo.SessionsFolder, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
                {
                    Trace.TraceWarning($"Could not export the checkpoint replay: {error}");
                    await Console.Error.WriteLineAsync(error.Message).ConfigureAwait(false);
                    Environment.ExitCode = 1;
                }
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

            CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.AssemblyName, null, RuntimeInfo.LocalesFolder);
            Catalog catalog = CatalogManager.Catalog;
            ActivityRunnerCommandLine commandLine = new ActivityRunnerCommandLine(args, catalog);
            if (commandLine.Result.Errors.Count != 0 || commandLine.ValidationError != null)
            {
                await ShowLaunchError(commandLine.ValidationError ?? string.Join(Environment.NewLine, commandLine.Result.Errors.Select(error => error.Message))).ConfigureAwait(false);
                return;
            }

            if (commandLine.Result.Action != null)
            {
                using (Stream standardOutput = Console.OpenStandardOutput())
                {
                    if (standardOutput == Stream.Null)
                    {
                        using (StringWriter output = new StringWriter())
                        {
                            Environment.ExitCode = await commandLine.Result.InvokeAsync(new InvocationConfiguration { Output = output }).ConfigureAwait(false);
                            MessageBox.Show(output.ToString(), RuntimeInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        }
                    }
                    else
                    {
                        Environment.ExitCode = await commandLine.Result.InvokeAsync().ConfigureAwait(false);
                    }
                }
                return;
            }

            string profileName = commandLine.ProfileName;
            ActivityLaunchRequest launchRequest = commandLine.LaunchRequest;
            ApplicationSession.Current.EnableDiagnosticCounting();

            ProfileModel profile;
            if (launchRequest is ActivityLaunchRequest.Journal journal)
            {
                bool portable = journal.Mode == ActivityLaunchRequest.JournalMode.ReplayPortableCheckpoint;
                bool exactContinue = journal.Mode == ActivityLaunchRequest.JournalMode.Continue;
                if (string.IsNullOrWhiteSpace(profileName))
                {
                    try
                    {
                        profileName = portable
                            ? await CommandLog.ReadPortableCheckpointProfileAsync(journal.Path, CancellationToken.None).ConfigureAwait(false)
                            : ((await RecoveryCatalog.ReadSessionSummaryAsync(journal.Path, CancellationToken.None).ConfigureAwait(false))?.ProfileName);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
                    {
                        Trace.TraceError($"Could not open replay or recovery metadata: {error}");
                        await ShowLaunchError(portable
                            ? catalog.GetString("Could not open the checkpoint replay in '{0}'.", journal.Path)
                            : exactContinue ? catalog.GetString("Could not open the closed session in '{0}'.", journal.Path)
                            : catalog.GetString("Could not open the recovery session '{0}'. Check the folder and its journal files.", journal.Path)).ConfigureAwait(false);
                        return;
                    }
                }

                profile = (await ((ProfileModel)null).GetProfiles(CancellationToken.None).ConfigureAwait(false)).GetByName(profileName);
                if (profile == null)
                {
                    ProfileModel current = await ((ProfileModel)null).Current(CancellationToken.None).ConfigureAwait(false);
                    if (string.Equals(current.Name, profileName, StringComparison.OrdinalIgnoreCase))
                        profile = current;
                }
                if (profile == null)
                {
                    await ShowLaunchError(portable
                        ? catalog.GetString("Checkpoint replay requires its original recording profile '{0}'.", profileName)
                        : exactContinue ? catalog.GetString("Exact Continue requires the original recording profile.")
                        : catalog.GetString("The recovery profile is unknown or unavailable. Specify an existing profile with {0}.", $"{ActivityRunnerLaunchArguments.ProfileOption} <name>")).ConfigureAwait(false);
                    return;
                }
            }
            else
            {
                profile = string.IsNullOrEmpty(profileName)
                    ? await ((ProfileModel)null).Current(CancellationToken.None).ConfigureAwait(false)
                    : await ((ProfileModel)null).Get(profileName, CancellationToken.None).ConfigureAwait(false);
            }

            ProfileUserSettingsModel userSettings = await profile.LoadSettingsModel<ProfileUserSettingsModel>(CancellationToken.None).ConfigureAwait(false);
            ApplicationSession.Current.SetLogLevel(userSettings.LogLevel);
            userSettings.MultiPlayer = commandLine.MultiplayerClient;

            //enables loading of dll for specific architecture(32 or 64bit) from distinct folders, useful when both versions require same name (as for soft_oal.dll)
            string path = Path.Combine(RuntimeInfo.ApplicationFolder, "Native", (Environment.Is64BitProcess) ? "x64" : "x86");
            NativeMethods.SetDllDirectory(path);

            try
            {
                using (GameHost game = new GameHost(userSettings))
                {
#pragma warning disable CA2000 // Dispose objects before losing scope
                    game.PushState(new GameStateRunActivity(launchRequest, commandLine.ShortJournalRollover, commandLine.InterimJournalCheckpoints));
#pragma warning restore CA2000 // Dispose objects before losing scope
                    game.Run();
                }
            }
            finally
            {
                ExportTestLog(userSettings);
            }
        }

        internal static void ExportTestLog(ProfileUserSettingsModel userSettings)
        {
            if (!string.Equals(userSettings.Parent?.Id, ProfileModel.TestingProfile, StringComparison.OrdinalIgnoreCase))
                return;

            string path = ApplicationSession.Current?.LogPath;
            if (path == null)
                return;

            try
            {
                Directory.CreateDirectory(userSettings.LogFilePath);
                using (FileStream destination = new FileStream(RuntimeInfo.LogFile(userSettings.LogFilePath, userSettings.LogFileName), FileMode.Append, FileAccess.Write, FileShare.Read))
                {
                    using (FileStream source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        source.CopyTo(destination);
                    if (ApplicationSession.Current.CrashPath != null)
                    {
                        using (FileStream crash = File.OpenRead(ApplicationSession.Current.CrashPath))
                            crash.CopyTo(destination);
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not update the combined activity test log: {error.Message}");
            }
        }

        private static async Task ShowLaunchError(string message)
        {
            await Console.Error.WriteLineAsync(message).ConfigureAwait(false);
            MessageBox.Show(message, RuntimeInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = -1;
        }

    }
}
