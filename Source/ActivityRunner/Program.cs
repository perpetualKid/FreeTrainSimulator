// COPYRIGHT 2013 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.CommandLine;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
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
        private static async Task Main(string[] args)
        {
            if (args.Length == 3 && args[0] == ActivityRunnerLaunchArguments.ExportSavePackCommand)
            {
                try
                {
                    await CommandLog.ExportCheckpointSavePackAsync(args[1], args[2], RuntimeInfo.RecoveryFolder, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
                {
                    Trace.TraceWarning($"Could not export the checkpoint replay: {error}");
                    Console.Error.WriteLine(error.Message);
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
                ShowLaunchError(commandLine.ValidationError ?? string.Join(Environment.NewLine, commandLine.Result.Errors.Select(error => error.Message)));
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
            string recoveryFolder = commandLine.RecoveryFolder;
            string replayCheckpointPath = commandLine.ReplayCheckpointPath;

            ProfileModel profile;
            if (recoveryFolder != null || replayCheckpointPath != null)
            {
                if (string.IsNullOrWhiteSpace(profileName))
                {
                    try
                    {
                        if (commandLine.PortableCheckpoint)
                            profileName = await CommandLog.ReadPortableCheckpointProfileAsync(replayCheckpointPath, CancellationToken.None).ConfigureAwait(false);
                        else
                            profileName = (await RecoveryCatalog.ReadSessionSummaryAsync(recoveryFolder, CancellationToken.None).ConfigureAwait(false))?.ProfileName;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
                    {
                        Trace.TraceError($"Could not open replay or recovery metadata: {error}");
                        ShowLaunchError(commandLine.PortableCheckpoint
                            ? catalog.GetString("Could not open the checkpoint replay in '{0}'.", replayCheckpointPath)
                            : catalog.GetString("Could not open the recovery session '{0}'. Check the folder and its journal files.", recoveryFolder));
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
                    ShowLaunchError(commandLine.PortableCheckpoint
                        ? catalog.GetString("Checkpoint replay requires its original recording profile '{0}'.", profileName)
                        : catalog.GetString("The recovery profile is unknown or unavailable. Specify an existing profile with {0}.", $"{ActivityRunnerLaunchArguments.ProfileOption} <name>"));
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
            userSettings.MultiPlayer = commandLine.MultiplayerClient;

            //enables loading of dll for specific architecture(32 or 64bit) from distinct folders, useful when both versions require same name (as for soft_oal.dll)
            string path = Path.Combine(RuntimeInfo.ApplicationFolder, "Native", (Environment.Is64BitProcess) ? "x64" : "x86");
            NativeMethods.SetDllDirectory(path);

            using (GameHost game = new GameHost(userSettings))
            {
#pragma warning disable CA2000 // Dispose objects before losing scope
                game.PushState(new GameStateRunActivity(commandLine.GameplayArguments.ToArray(), recoveryFolder, replayCheckpointPath, commandLine.PortableCheckpoint));
#pragma warning restore CA2000 // Dispose objects before losing scope
                game.Run();
            }
        }

        private static void ShowLaunchError(string message)
        {
            Console.Error.WriteLine(message);
            MessageBox.Show(message, RuntimeInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = -1;
        }

    }
}
