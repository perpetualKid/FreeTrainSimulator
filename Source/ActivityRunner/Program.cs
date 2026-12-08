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
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Native;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using GetText;

using Orts.ActivityRunner.Processes;
using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.Debugging;

[assembly: CLSCompliant(false)]

namespace Orts.ActivityRunner
{
    internal static class Program
    {
        private const string recoveryOption = "RecoverCommandJournal";
        private static readonly char[] optionSeparators = new[] { '=', ':' };

        public static Viewer Viewer;
        public static SoundDebugForm SoundDebugForm;

        /// <summary>
        /// The main entry point for the application.
        /// </summary>
        private static async Task Main(string[] args)
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);

            List<string> argumentList = args.ToList();
            string profileName = ParseCommandLineOption(argumentList, "Profile");
            string recoveryFolder = TakeRecoveryFolderOption(argumentList);
            bool recordCommandJournal = argumentList.RemoveAll(argument => string.Equals(argument, "-CommandJournal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(argument, "/CommandJournal", StringComparison.OrdinalIgnoreCase)) > 0;

            ProfileModel profile;
            if (!string.IsNullOrWhiteSpace(recoveryFolder))
            {
                if (string.IsNullOrWhiteSpace(profileName))
                {
                    try
                    {
                        RecoverySummary summary = await RecoveryCatalog.ReadSessionSummaryAsync(recoveryFolder, CancellationToken.None).ConfigureAwait(false);
                        profileName = summary?.ProfileName;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
                    {
                        Trace.TraceError($"Command journal recovery could not open '{recoveryFolder}': {error}");
                        CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.AssemblyName, null, RuntimeInfo.LocalesFolder);
                        ShowRecoveryError(CatalogManager.Catalog.GetString("Could not open the recovery session '{0}'. Check the folder and its journal files.", recoveryFolder));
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
                    CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.AssemblyName, null, RuntimeInfo.LocalesFolder);
                    ShowRecoveryError(CatalogManager.Catalog.GetString("The recovery profile is unknown or unavailable. Specify an existing profile with {0}.", "-Profile=<name>"));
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
            userSettings.MultiPlayer = recoveryFolder == null && !string.IsNullOrEmpty(ParseCommandLineOption(argumentList, "MultiplayerClient"));

            //enables loading of dll for specific architecture(32 or 64bit) from distinct folders, useful when both versions require same name (as for soft_oal.dll)
            string path = Path.Combine(RuntimeInfo.ApplicationFolder, "Native", (Environment.Is64BitProcess) ? "x64" : "x86");
            NativeMethods.SetDllDirectory(path);

            using (GameHost game = new GameHost(userSettings))
            {
#pragma warning disable CA2000 // Dispose objects before losing scope
                game.PushState(new GameStateRunActivity(argumentList.ToArray(), recordCommandJournal, recoveryFolder));
#pragma warning restore CA2000 // Dispose objects before losing scope
                game.Run();
            }
        }

        private static void ShowRecoveryError(string message)
        {
            Console.Error.WriteLine(message);
            MessageBox.Show(message, RuntimeInfo.ProductName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = -1;
        }

        private static string TakeRecoveryFolderOption(List<string> arguments)
        {
            int index = arguments.FindIndex(argument => argument.Length > 1 && (argument[0] is '-' or '/')
                && string.Equals(argument[1..].Split(optionSeparators, 2)[0], recoveryOption, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
                return null;

            string option = arguments[index];
            arguments.RemoveAt(index);
            // A bare switch requests recovery but must not fall through to normal startup.
            return option.Length > recoveryOption.Length + 1 ? option[(recoveryOption.Length + 2)..] : string.Empty;
        }

        private static string ParseCommandLineOption(List<string> arguments, string argumentName)
        {

            string argumentValue = arguments.Where(a => a.StartsWith($"-{argumentName}", StringComparison.OrdinalIgnoreCase) || 
            a.StartsWith($"/{argumentName}", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();

            if (!string.IsNullOrEmpty(argumentValue))
            {
                arguments.RemoveAll(a => a.StartsWith($"-{argumentName}", StringComparison.OrdinalIgnoreCase) || 
                a.StartsWith($"/{argumentName}", StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(argumentValue))
            {
                string[] kvp = argumentValue.Split(optionSeparators, 2);

                string v = kvp.Length > 1 ? kvp[1] : "yes";
                return v;
            }
            return argumentValue;
        }
    }
}
