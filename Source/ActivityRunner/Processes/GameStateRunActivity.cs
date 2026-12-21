// COPYRIGHT 2009, 2010, 2011, 2012, 2013 by the Open Rails project.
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
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Native;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using GetText;

using MemoryPack;

using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.Primitives;
using Orts.Formats.Msts;
using Orts.Simulation;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Multiplayer.Messaging;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Signalling;

namespace Orts.ActivityRunner.Processes
{
    internal sealed partial class GameStateRunActivity : GameState
    {
        private static readonly char[] separatorChars = new char[] { '/', '\\' };

        private Simulator simulator;

        private static Viewer Viewer { get { return Program.Viewer; } set { Program.Viewer = value; } }
        private LoadingPrimitive loading;
        private LoadingScreenPrimitive loadingScreen;
        private LoadingBarPrimitive loadingBar;
        private TimetableLoadingBarPrimitive timetableLoadingBar;
        private Matrix loadingMatrix = Matrix.Identity;

        private readonly ActivityLaunchRequest launchRequest;
        private readonly bool shortJournalRollover;
        private readonly bool interimJournalCheckpoints;

        public GameStateRunActivity(ActivityLaunchRequest launchRequest, bool shortJournalRollover)
            : this(launchRequest, shortJournalRollover, false)
        {
        }

        public GameStateRunActivity(ActivityLaunchRequest launchRequest, bool shortJournalRollover, bool interimJournalCheckpoints)
        {
            this.launchRequest = launchRequest ?? throw new ArgumentNullException(nameof(launchRequest));
            this.shortJournalRollover = shortJournalRollover;
            this.interimJournalCheckpoints = interimJournalCheckpoints;
        }

        protected override void Dispose(bool disposing)
        {
            loading?.Dispose();
            loadingScreen?.Dispose();
            loadingBar?.Dispose();
            timetableLoadingBar?.Dispose();
            base.Dispose(disposing);
        }

        public override async ValueTask Restore(GameSaveState saveState)
        {
            ArgumentNullException.ThrowIfNull(saveState, nameof(saveState));

            await ActivityEvaluation.Instance.Restore(saveState.Payload.Evaluation).ConfigureAwait(false);
        }

        internal override void Update(RenderFrame frame, GameTime gameTime)
        {
            UpdateLoading();

            if (loading != null)
            {
                frame.AddPrimitive(loading.Material, loading, RenderPrimitiveGroup.Overlay, ref loadingMatrix);
            }

            if (loadingScreen != null)
            {
                frame.AddPrimitive(loadingScreen.Material, loadingScreen, RenderPrimitiveGroup.Overlay, ref loadingMatrix);
            }

            if (loadingBar != null)
            {
                loadingBar.Material.Shader.LoadingPercent = loadedPercent;
                frame.AddPrimitive(loadingBar.Material, loadingBar, RenderPrimitiveGroup.Overlay, ref loadingMatrix);
            }
            if (simulator != null && simulator.TimetableMode && timetableLoadingBar != null && simulator.TimetableLoadedFraction < 0.99f)    // 0.99 to hide loading bar at end of timetable pre-run
            {
                timetableLoadingBar.Material.Shader.LoadingPercent = simulator.TimetableLoadedFraction;
                frame.AddPrimitive(timetableLoadingBar.Material, timetableLoadingBar, RenderPrimitiveGroup.Overlay, ref loadingMatrix);
            }

            base.Update(frame, gameTime);
        }

        internal override async Task Load()
        {
            // Load loading image first!
            loading ??= new LoadingPrimitive(Game);
            loadingBar ??= new LoadingBarPrimitive(Game);
            timetableLoadingBar ??= new TimetableLoadingBarPrimitive(Game);

            try
            {
                if (Game.UserSettings.LogLevel != TraceEventType.Critical)
                    Game.UserSettings.Log();
                if (launchRequest is ActivityLaunchRequest.Journal journal)
                {
                    await LoadCommandJournalAsync(journal).ConfigureAwait(false);
                    return;
                }

                if (launchRequest is not ActivityLaunchRequest.Gameplay gameplay)
                    throw new InvalidOperationException("Unsupported activity launch request.");
                profileSelections = await ResolveSelectionsFromCommandLine(gameplay.Arguments).ConfigureAwait(false);
                await InitLoading(profileSelections).ConfigureAwait(false);

                switch (profileSelections.GamePlayAction)
                {
                    case GamePlayAction.SingleplayerNewGame:
                    case GamePlayAction.SinglePlayerTimetableGame:
                    case GamePlayAction.MultiplayerClientGame:
                        await Start(profileSelections).ConfigureAwait(false);
                        break;
                    case GamePlayAction.SingleplayerResume:
                        await Resume(profileSelections).ConfigureAwait(false);
                        break;
                    case GamePlayAction.SingleplayerReplay:
                        await Replay(profileSelections).ConfigureAwait(false);
                        break;
                    case GamePlayAction.SingleplayerReplayFromSave:
                        await ReplayFromSave(profileSelections).ConfigureAwait(false);
                        break;
                    case GamePlayAction.SinglePlayerResumeTimetableGame:
                        break;
                    case GamePlayAction.MultiplayerClientResumeSave:
                        break;
                    case GamePlayAction.TestActivity:
                        await TestActivity(profileSelections).ConfigureAwait(false);
                        break;
                    case GamePlayAction.None:
                    default:
                        MessageBox.Show($"To start {RuntimeInfo.ProductName}, please run 'FreeTrainSimulator.exe'.\n\n"
                                + "If you are attempting to debug this component, please run 'FreeTrainSimulator.exe' and execute the scenario you are interested in. "
                                + "In the log file, the command-line arguments used will be listed at the top. "
                                + "You should then configure your debug environment to execute this component with those command-line arguments.",
                                $"{Application.ProductName}  {VersionInfo.Version}");
                        Game.Exit();
                        break;
                }
            }
            catch (OperationCanceledException) when (Game.LoaderProcess.CancellationToken.IsCancellationRequested)
            {
                Trace.TraceInformation("Activity loading canceled during shutdown.");
                return;
            }
            catch (SavedRouteTopologyMismatchException error) when (profileSelections?.GamePlayAction == GamePlayAction.SingleplayerResume)
            {
                Trace.TraceWarning($"Saved route topology did not match during Resume: {error}");
                ExitLaunchWithError(CatalogManager.Catalog.GetString("This save cannot be resumed because its signalling or track layout does not match the installed route. Use the original route version or start a new game."));
                return;
            }
            catch (Exception error) when (!Debugger.IsAttached)
            {
                ApplicationSession.Current?.ReportCrash(error);
                if (Game.UserSettings.ErrorDialogEnabled)
                {
                    // If we had a load error but the inner error is one we handle here specially, unwrap it and discard the extra file information.
                    if (error is FileLoadException fileLoadException && !IsReplayLoadError(fileLoadException) && (fileLoadException.InnerException is FileNotFoundException || fileLoadException.InnerException is DirectoryNotFoundException))
                        error = fileLoadException.InnerException;

                    if (error is FileLoadException replayError && IsReplayLoadError(replayError))
                        MessageBox.Show(Viewer.Catalog.GetString("Replay could not be opened. You can still resume a valid game save."),
                            $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    else if (error is InvalidCommandLineException invalidCommandLineException)
                        MessageBox.Show($"{RuntimeInfo.ProductName} was started with an invalid command-line. {error.Message} Arguments given:\n\n{invalidCommandLineException.ArgumentsList}",
                            $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    else if (error is MissingTrackNodeException)
                        MessageBox.Show($"{RuntimeInfo.ProductName} detected a track section which is not present in tsection.dat and cannot continue.\n\n" +
                            "Most likely you don't have the XTracks or Ytracks version needed for this route.",
                            $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    else if (error is FileNotFoundException fileNotFoundException)
                    {
                        MessageBox.Show($"An essential file is missing and {RuntimeInfo.ProductName} cannot continue.\n\n" +
                                $"    {fileNotFoundException.FileName}",
                                $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    else if (error is DirectoryNotFoundException directoryNotFoundException)
                    {
                        // This is a hack to try and extract the actual file name from the exception message. It isn't available anywhere else.
                        Match match = filenameRegex().Match(directoryNotFoundException.Message);
                        string fileName = match.Groups[1].Success ? match.Groups[1].Value : directoryNotFoundException.Message;
                        MessageBox.Show($"An essential folder is missing and {RuntimeInfo.ProductName} cannot continue.\n\n" +
                                $"    {fileName}",
                                $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                    else
                    {
                        string errorSummary = error.GetType().FullName + ": " + error.Message;
                        string logFile = ApplicationSession.Current?.CrashPath ?? ApplicationSession.Current?.LogPath;
                        DialogResult openTracker = MessageBox.Show($"A fatal error has occured and {RuntimeInfo.ProductName} cannot continue.\n\n" +
                                $"    {errorSummary}\n\n" +
                                $"This error may be due to bad data or a bug. You can help improve {RuntimeInfo.ProductName} by reporting this error in our bug tracker at {RuntimeInfo.BugTrackerUrl} and attaching the log file {logFile}.\n\n" +
                                ">>> Click OK to report this error on the GitHub bug tracker <<<",
                                $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OKCancel, MessageBoxIcon.Error);
                        if (openTracker == DialogResult.OK)
                            SystemInfo.OpenBrowser(RuntimeInfo.BugTrackerUrl);
                    }
                }
                // Make sure we quit after handling an error.
                Program.ExportTestLog(Game.UserSettings);
                Game.Exit();
                Environment.Exit(-1);
            }
            if (!Game.LoaderProcess.CancellationToken.IsCancellationRequested)
                await UninitLoading().ConfigureAwait(false);
        }

        private async Task LoadCommandJournalAsync(ActivityLaunchRequest.Journal journal)
        {
            CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.AssemblyName, null, RuntimeInfo.LocalesFolder);
            Catalog catalog = CatalogManager.Catalog;
            bool visibleJournalReplay = journal.PlayFromOrigin || journal.Mode == ActivityLaunchRequest.JournalMode.ReplayFromPreviousSave;
            bool exactContinue = journal.Mode == ActivityLaunchRequest.JournalMode.Continue;

            CancellationToken cancellationToken = Game.LoaderProcess.CancellationToken;
            bool incompleteTail = false;
            ViewerSaveState continuedViewer = null;
            try
            {
                string journalFolder = exactContinue || journal.Mode == ActivityLaunchRequest.JournalMode.Recover ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(journal.Path)) : null;
                using (FileStream sessionLease = journalFolder != null && RecoverySessionStorage.IsManagedSessionFolder(RuntimeInfo.SessionsFolder, journalFolder)
                    && Guid.TryParseExact(Path.GetFileName(journalFolder), "N", out Guid sessionId) && sessionId != Guid.Empty ? RecoverySessionLease.AcquireSessionReadLease(Path.GetDirectoryName(journalFolder), sessionId) : null)
                {
                    switch (journal.Mode)
                    {
                        case ActivityLaunchRequest.JournalMode.Continue:
                            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                            (simulator, continuedViewer) = await CommandLog.ContinueCommandJournalAsync(journalFolder, Game.UserSettings.Name,
                                InitializeRecoveryExploreAsync, cancellationToken).ConfigureAwait(false);
                            break;
                        case ActivityLaunchRequest.JournalMode.Recover:
                            ImmutableArray<(string JournalPath, string BaselinePath)> pairs = RecoveryCatalog.DiscoverSessionPairs(journalFolder);
                            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                            (simulator, incompleteTail) = await CommandLog.RecoverCommandJournalAsync(pairs, CommandJournalRecovery.DefaultMarginSeconds, InitializeRecoveryExploreAsync, cancellationToken).ConfigureAwait(false);
                            await CommandJournalRecovery.AdvanceToCutoffAsync(simulator, cancellationToken).ConfigureAwait(false);
                            break;
                        case ActivityLaunchRequest.JournalMode.ReplayLocalCheckpoint:
                        case ActivityLaunchRequest.JournalMode.ReplayPortableCheckpoint:
                            string checkpointPath = Path.GetFullPath(journal.Path);
                            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                            simulator = await CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, RuntimeInfo.SessionsFolder, Game.UserSettings.Name,
                                journal.Mode == ActivityLaunchRequest.JournalMode.ReplayPortableCheckpoint, InitializeRecoveryExploreAsync, cancellationToken).ConfigureAwait(false);
                            if (simulator.ActivityType == ActivityType.Activity && simulator.ActivityFile.Activity.Traffic != null)
                            {
                                Trace.TraceWarning($"Best-effort replay of '{checkpointPath}': AI traffic and signals may differ from the original run.");
                                MessageBox.Show(catalog.GetString("Best-effort replay: AI traffic and signals may differ from the original run."),
                                    $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                            }
                            if (!journal.PlayFromOrigin)
                                await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, cancellationToken).ConfigureAwait(false);
                            break;
                        case ActivityLaunchRequest.JournalMode.ReplayFromPreviousSave:
                            string destinationPath = Path.GetFullPath(journal.Path);
                            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
                            simulator = await CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(destinationPath, RuntimeInfo.UserDataFolder, RuntimeInfo.SessionsFolder,
                                Game.UserSettings.Name, InitializeRecoveryExploreAsync, cancellationToken).ConfigureAwait(false);
                            break;
                        default:
                            throw new InvalidOperationException($"Unsupported journal launch mode: {journal.Mode}.");
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
                or ArgumentException or NotSupportedException or KeyNotFoundException or MissingTrackNodeException)
            {
                Trace.TraceError($"Command journal playback failed for '{journal.Path}': {error}");
                ExitLaunchWithError(journal.Mode switch
                {
                    ActivityLaunchRequest.JournalMode.Recover => catalog.GetString("Could not recover the command journal from '{0}'. Check the log for details.", journal.Path),
                    ActivityLaunchRequest.JournalMode.Continue => catalog.GetString("Could not continue the closed session from '{0}'. Check the log for details.", journal.Path),
                    ActivityLaunchRequest.JournalMode.ReplayFromPreviousSave => catalog.GetString("Could not replay from a previous save to '{0}'. Check the log for details.", journal.Path),
                    _ => catalog.GetString("Could not replay to the saved checkpoint '{0}'. Check the log for details.", journal.Path),
                });
                return;
            }

            bool viewerAccepted = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                InitializeViewer();
                if (exactContinue)
                {
                    try
                    {
                        await Viewer.Restore(continuedViewer).ConfigureAwait(false);
                        if (simulator.PlayerLocomotive?.CruiseControl != null)
                            simulator.PlayerLocomotive.CruiseControl.SelectedSpeedPressed = false;
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or ArgumentException or IndexOutOfRangeException)
                    {
                        Trace.TraceError($"Could not restore the Exact Continue viewer for '{journal.Path}': {error}");
                        ExitLaunchWithError(catalog.GetString("Could not continue the closed session from '{0}'. Check the log for details.", journal.Path));
                        return;
                    }
                    if (Game.UserSettings.RecoveryRecording)
                        await StartCommandJournalAsync(profileSelections, journalOnlyReplay: true).ConfigureAwait(false);
                }
                if (incompleteTail)
                {
                    Trace.TraceWarning($"Command journal recovery skipped an incomplete final write in '{journal.Path}'.");
                    simulator.Confirmer.Message(ConfirmLevel.Warning, Viewer.Catalog.GetString("An incomplete final journal write was skipped. Recovery used only committed progress."));
                }
#pragma warning disable CA2000 // Dispose objects before losing scope
                Game.ReplaceState(new GameStateViewer3D(Viewer, recoveredCommandJournal: !visibleJournalReplay && !exactContinue, visibleJournalReplay, exactContinue));
#pragma warning restore CA2000 // Dispose objects before losing scope
                viewerAccepted = true;
            }
            finally
            {
                if (!viewerAccepted)
                    simulator.Stop();
            }
            if (!cancellationToken.IsCancellationRequested)
                await UninitLoading().ConfigureAwait(false);
        }

        private async Task<Simulator> InitializeRecoveryExploreAsync(ProfileSelectionsModel selections, CancellationToken cancellationToken)
        {
            profileSelections = selections;
            selections.Log();
            await InitLoading(selections).ConfigureAwait(false);
            await InitSimulator(Game.UserSettings, selections, cancellationToken).ConfigureAwait(false);
            // PauseAtStart is a desktop preference; the replay scheduler pauses at the recovery cutoff.
            simulator.GamePaused = false;
            return simulator;
        }

        private void ExitLaunchWithError(string message)
        {
            Trace.TraceError(message);
            if (Game.UserSettings.ErrorDialogEnabled)
                MessageBox.Show(message, $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Environment.ExitCode = -1;
            Game.Exit();
        }

        /// <summary>
        /// Run the specified activity from the beginning.
        /// This is the start for MSTS Activity or Explorer mode or Timetable mode
        /// </summary>
        private async ValueTask Start(ProfileSelectionsModel profileSelections)
        {
            profileSelections.Log();
            await InitSimulator(Game.UserSettings, profileSelections, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            Game.LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
            switch (profileSelections.ActivityType)
            {
                case ActivityType.TimeTable:
                    simulator.StartTimetable(Game.LoaderProcess.CancellationToken);
                    break;
                default:
                    simulator.Start(Game.LoaderProcess.CancellationToken);
                    break;
            }

            if (MultiPlayerManager.IsMultiPlayer())
            {
                MultiPlayerManager.Instance().Connect();
                MultiPlayerManager.Broadcast(new PlayerStateMessage(simulator.Trains[0]));
                // wait 2 seconds to see if you get a reply from server with updated position/consist data, else go on

                await Task.Delay(2000, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
                if (simulator.Trains[0].RequestJump)
                {
                    simulator.Trains[0].UpdateRemoteTrainPos(0);
                }
            }

            InitializeViewer();
            bool exploreMode = profileSelections.ActivityType is ActivityType.Explorer or ActivityType.ExploreActivity;
            if (Game.UserSettings.RecoveryRecording && profileSelections.GamePlayAction == GamePlayAction.SingleplayerNewGame
                && (exploreMode || profileSelections.ActivityType == ActivityType.Activity) && !MultiPlayerManager.IsMultiPlayer())
                await StartCommandJournalAsync(profileSelections, journalOnlyReplay: exploreMode).ConfigureAwait(false);

#pragma warning disable CA2000 // Dispose objects before losing scope
            Game.ReplaceState(new GameStateViewer3D(Viewer));
#pragma warning restore CA2000 // Dispose objects before losing scope
        }

        private async Task StartCommandJournalAsync(ProfileSelectionsModel profileSelections, bool journalOnlyReplay)
        {
            (Guid sessionId, string recoveryRoot) = ApplicationSession.GetRecoveryRunLocation();
            FileStream sessionLease = null;
            try
            {
                sessionLease = RecoverySessionLease.AcquireSessionLease(recoveryRoot, sessionId);
                string sessionFolder = Path.Combine(recoveryRoot, sessionId.ToString("N"));
                Directory.CreateDirectory(sessionFolder);
                string journalPath = Path.Combine(sessionFolder, "0001.journal");
                string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
                CommandJournalRecording recording = await simulator.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, sessionId,
                    Guid.NewGuid(), profileSelections, journalOnlyReplay, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
                Trace.TraceInformation($"Command journal recording started: {journalPath}");
                if (journalOnlyReplay)
                    Trace.TraceInformation("The command journal is the source of new replay history for this Explore run.");
                Viewer.BeginCommandJournalSession(recording, sessionId, sessionFolder, sessionLease);
                sessionLease = null;
            }
            catch (Exception error) when (CommandJournalSession.IsPublicationFailure(error))
            {
                Trace.TraceWarning($"Command journal could not start: {error}");
                Viewer.NotifyCommandJournalStartFailure();
            }
            finally
            {
                if (sessionLease != null)
                    await sessionLease.DisposeAsync().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Resume a saved game.
        /// </summary>
        private async ValueTask Resume(ProfileSelectionsModel profileSelections)
        {
            // First use the .save file to check the validity and extract the route and activity.
            CancellationToken cancellationToken = Game.LoaderProcess.CancellationToken;
            GameSaveState saveState = await GameSaveFile.ReadAsync(profileSelections.GameSaveFile, cancellationToken).ConfigureAwait(false);
            if (saveState.Payload.ProfileSelections == null || saveState.Payload.Simulator == null || saveState.Payload.Viewer == null)
                throw new InvalidDataException($"The save '{profileSelections.GameSaveFile}' does not contain a valid game snapshot.");
            ProfileSelectionsModel importedSelections = await ReadImportedSelectionsAsync(profileSelections.GameSaveFile, saveState, cancellationToken).ConfigureAwait(false);
            ProfileSelectionsModel selections = importedSelections ?? saveState.Payload.ProfileSelections;
            selections.Log();
            await InitSimulator(Game.UserSettings, selections, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            simulator.BeforeRestore(saveState.Metadata.Path, saveState.Metadata.InitialLocation);

            if (importedSelections != null)
                await simulator.RestoreImportedSaveAsync(saveState.Payload.Simulator).ConfigureAwait(false);
            else
                await simulator.Restore(saveState.Payload.Simulator).ConfigureAwait(false);

            InitializeViewer();
            if (MultiPlayerManager.IsMultiPlayer())
            {
                if (saveState.Payload.ProfileSelections.ActivityType == ActivityType.Activity)
                    await simulator.SetPathAndConsist().ConfigureAwait(false);
                MultiPlayerManager.Broadcast(new PlayerStateMessage(simulator.Trains[0]));
            }
            await Viewer.Restore(saveState.Payload.Viewer).ConfigureAwait(false);
            AdoptSavedDrivingSession(saveState, selections, importedSelections != null);

            if (simulator.PlayerLocomotive?.CruiseControl != null)
                simulator.PlayerLocomotive.CruiseControl.SelectedSpeedPressed = false;
            bool legacyHistoryUnavailable = false;
            try
            {
                await simulator.Log.LoadReplayHistoryAsync(Path.ChangeExtension(profileSelections.GameSaveFile, FileNameExtensions.ReplayFile), saveState.Payload.Simulator.ClockTime, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Resuming without replay history: {error}");
                simulator.Log.MarkReplayHistoryUnavailable();
                legacyHistoryUnavailable = true;
            }

            bool standaloneExplore = selections.ActivityType is ActivityType.Explorer or ActivityType.ExploreActivity
                && !MultiPlayerManager.IsMultiPlayer();
            if (standaloneExplore)
                simulator.Log.NoteStandaloneExploreResume(selections.StartTime.ToTimeSpan().TotalSeconds);
            else
                simulator.Log.NoteSnapshotResume();
            simulator.Log.ReleaseRestoredPlayerBatteryButtons();
            if (Game.UserSettings.RecoveryRecording && standaloneExplore)
                await StartCommandJournalAsync(selections, false).ConfigureAwait(false);
            else if (legacyHistoryUnavailable || simulator.Log.JournalOnlyReplay)
                simulator.Confirmer.Message(ConfirmLevel.Warning, Viewer.Catalog.GetString("Game resumed without replay history. New saves from this session will not have a replay."));

#pragma warning disable CA2000 // Dispose objects before losing scope
            Game.ReplaceState(new GameStateViewer3D(Viewer));
#pragma warning restore CA2000 // Dispose objects before losing scope
        }

        /// <summary>
        /// Replay a saved game.
        /// </summary>
        private async ValueTask Replay(ProfileSelectionsModel profileSelections)
        {
            // First use the .save file to extract the route and activity.
            GameSaveState saveState = await GameSaveFile.ReadAsync(profileSelections.GameSaveFile, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            ProfileSelectionsModel importedSelections = await ReadImportedSelectionsAsync(profileSelections.GameSaveFile, saveState, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            await ReplayFromOriginAsync(profileSelections.GameSaveFile, saveState, importedSelections).ConfigureAwait(false);
        }

        private async ValueTask ReplayFromOriginAsync(string savePath, GameSaveState saveState, ProfileSelectionsModel importedSelections)
        {
            await Restore(saveState).ConfigureAwait(false);
            ProfileSelectionsModel selections = importedSelections ?? saveState.Payload.ProfileSelections;
            selections.Log();

            await InitSimulator(Game.UserSettings, selections, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            Game.LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
            simulator.Start(Game.LoaderProcess.CancellationToken);
            InitializeViewer();

            // Load command log to replay
            string replayFile = Path.ChangeExtension(savePath, FileNameExtensions.ReplayFile);
            await LoadReplayLogAsync(simulator.Log, replayFile, saveState.Payload.Simulator.ClockTime, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            PrepareReplayLog(simulator.Log, replayFile, 0);
            CommandLog.ReportReplayCommands(simulator.PendingReplayEntries);
            simulator.Log.BeginReplay(Game.UserSettings.ReplayPause, Game.UserSettings.ReplayPauseDuration);
            AdoptSavedDrivingSession(saveState, selections, importedSelections != null);
            Viewer.InitReplay();

#pragma warning disable CA2000 // Dispose objects before losing scope
            Game.ReplaceState(new GameStateViewer3D(Viewer));
#pragma warning restore CA2000 // Dispose objects before losing scope
        }

        /// <summary>
        /// Replay the last segment of a saved game.
        /// </summary>
        private async ValueTask ReplayFromSave(ProfileSelectionsModel profileSelections)
        {
            string SnapshotPath(ReplaySaveMarker marker) => SaveFileResolver.ResolveManualReplayCheckpoint(profileSelections.GameSaveFile, marker.FileStem);

            CancellationToken cancellationToken = Game.LoaderProcess.CancellationToken;
            GameSaveState targetSave = await GameSaveFile.ReadAsync(profileSelections.GameSaveFile, cancellationToken).ConfigureAwait(false);
            ProfileSelectionsModel importedSelections = await ReadImportedSelectionsAsync(profileSelections.GameSaveFile, targetSave, cancellationToken).ConfigureAwait(false);
            if (importedSelections != null)
            {
                // Manual markers are filenames, not provenance for other imported snapshots.
                await ReplayFromOriginAsync(profileSelections.GameSaveFile, targetSave, importedSelections).ConfigureAwait(false);
                return;
            }
            string logFile = Path.ChangeExtension(profileSelections.GameSaveFile, FileNameExtensions.ReplayFile);
            ReplayHistorySnapshot history;
            try
            {
                history = await CommandLog.ReadReplayHistoryAsync(logFile, targetSave.Payload.Simulator.ClockTime, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                throw new FileLoadException("Could not load replay history.", logFile, error);
            }
            // Checkpoints do not restore the external vigilance countdown or penalty phase.
            int checkpoint = Game.UserSettings.Alerter && Game.UserSettings.AlerterExternal
                ? -1 : CommandLog.FindReplayCheckpoint(history, marker => File.Exists(SnapshotPath(marker)));
            ProfileSelectionsModel restoredSelections = targetSave.Payload.ProfileSelections;
            while (checkpoint >= 0)
            {
                ReplaySaveMarker marker = (ReplaySaveMarker)history.Entries[checkpoint];
                GameSaveState saveState;
                try
                {
                    string checkpointPath = SnapshotPath(marker);
                    saveState = await GameSaveFile.ReadAsync(checkpointPath, cancellationToken).ConfigureAwait(false);
                    if (await ImportedSaveFolder.ReadAsync(checkpointPath, saveState.Payload.ProfileSelections?.RouteId, cancellationToken).ConfigureAwait(false) != null)
                    {
                        checkpoint = CommandLog.FindReplayCheckpoint(history, candidate => candidate.ClockTime < marker.ClockTime && File.Exists(SnapshotPath(candidate)));
                        continue;
                    }
                }
                catch (InvalidDataException error)
                {
                    Trace.TraceWarning($"Skipping unreadable replay checkpoint '{marker.FileStem}': {error.Message}");
                    checkpoint = CommandLog.FindReplayCheckpoint(history, candidate => candidate.ClockTime < marker.ClockTime && File.Exists(SnapshotPath(candidate)));
                    continue;
                }
                if (saveState.Payload.Simulator.ClockTime != marker.ClockTime)
                    throw new FileLoadException("The previous snapshot clock does not match its replay marker.", logFile);
                if (!MatchesManualReplayCheckpoint(targetSave, saveState))
                {
                    Trace.TraceWarning("Skipping replay checkpoint '{0}': it belongs to a different driving session or scenario.", marker.FileStem);
                    checkpoint = CommandLog.FindReplayCheckpoint(history, candidate => candidate.ClockTime < marker.ClockTime && File.Exists(SnapshotPath(candidate)));
                    continue;
                }
                saveState.Payload.ProfileSelections.Log();

                await InitSimulator(Game.UserSettings, saveState.Payload.ProfileSelections, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                simulator.BeforeRestore(saveState.Metadata.Path, saveState.Metadata.InitialLocation);
                await simulator.Restore(saveState.Payload.Simulator).ConfigureAwait(false);

                if (!simulator.Log.CanReplayTractionSwitchCheckpoint(history))
                {
                    Trace.TraceWarning("Skipping replay checkpoint '{0}': restored traction-switch state is incomplete.", marker.FileStem);
                    checkpoint = CommandLog.FindReplayCheckpoint(history, candidate => candidate.ClockTime < marker.ClockTime && File.Exists(SnapshotPath(candidate)));
                    continue;
                }

                InitializeViewer();
                await Viewer.Restore(saveState.Payload.Viewer).ConfigureAwait(false);
                if (saveState.Payload.Simulator.PlayerIsInCab.HasValue)
                    simulator.PlayerIsInCab = saveState.Payload.Simulator.PlayerIsInCab.Value;
                restoredSelections = saveState.Payload.ProfileSelections;
                break;
            }

            if (checkpoint < 0)
            {
                // No save file found so just replay from start
                targetSave.Payload.ProfileSelections.Log();
                await InitSimulator(Game.UserSettings, targetSave.Payload.ProfileSelections, cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();
                simulator.Start(cancellationToken);
                InitializeViewer();
            }
            CommandLog log = simulator.Log;
            log.InstallReplayHistory(history, cancellationToken);
            PrepareReplayLog(log, logFile, checkpoint + 1);
            CommandLog.ReportReplayCommands(simulator.PendingReplayEntries);
            log.BeginReplay(Game.UserSettings.ReplayPause, Game.UserSettings.ReplayPauseDuration);
            simulator.InitializeDrivingSession(restoredSelections, targetSave.Metadata.DrivingSession);
            GameStateRunActivity.profileSelections = restoredSelections;
            Viewer.InitReplay();

#pragma warning disable CA2000 // Dispose objects before losing scope
            Game.ReplaceState(new GameStateViewer3D(Viewer));
#pragma warning restore CA2000 // Dispose objects before losing scope
        }

        private async Task<ProfileSelectionsModel> ReadImportedSelectionsAsync(string savePath, GameSaveState saveState, CancellationToken cancellationToken)
        {
            ProfileSelectionsModel saved = saveState.Payload.ProfileSelections;
            string folder = await ImportedSaveFolder.ReadAsync(savePath, saved?.RouteId, cancellationToken).ConfigureAwait(false);
            if (folder == null)
                return null;
            if (saveState.Metadata.MultiplayerGame || Game.UserSettings.MultiPlayer
                || !string.Equals(saved?.RouteId, saveState.Metadata.Route, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The imported save is not a single-player snapshot of the selected route.");
            return saved with { FolderName = folder };
        }

        private void AdoptSavedDrivingSession(GameSaveState saveState, ProfileSelectionsModel selections, bool imported)
        {
            DrivingSessionMetadata inherited = saveState.Metadata.DrivingSession;
            if (imported && inherited != null && inherited.SessionId != Guid.Empty)
                inherited = simulator.DrivingSession with { SessionId = inherited.SessionId };
            simulator.InitializeDrivingSession(selections, inherited);
            profileSelections = selections;
        }

        internal static bool MatchesManualReplayCheckpoint(GameSaveState targetSave, GameSaveState checkpoint)
        {
            Guid targetId = targetSave.Metadata.DrivingSession?.SessionId ?? Guid.Empty;
            Guid checkpointId = checkpoint.Metadata.DrivingSession?.SessionId ?? Guid.Empty;
            if (targetId != Guid.Empty && checkpointId != Guid.Empty && targetId != checkpointId)
                return false;

            ProfileSelectionsModel target = targetSave.Payload.ProfileSelections;
            ProfileSelectionsModel earlier = checkpoint.Payload.ProfileSelections;
            if (target == null || earlier == null || target.ActivityType != earlier.ActivityType
                || !SameIdentifier(target.FolderName, earlier.FolderName) || !SameIdentifier(target.RouteId, earlier.RouteId))
                return false;

            return target.ActivityType switch
            {
                ActivityType.Activity => SameIdentifier(target.ActivityId, earlier.ActivityId),
                ActivityType.Explorer or ActivityType.ExploreActivity => SameIdentifier(target.PathId, earlier.PathId),
                ActivityType.TimeTable => SameIdentifier(target.TimetableSet, earlier.TimetableSet)
                    && SameIdentifier(target.TimetableName, earlier.TimetableName) && SameIdentifier(target.TimetableTrain, earlier.TimetableTrain),
                _ => false,
            };

            static bool SameIdentifier(string target, string earlier) => !string.IsNullOrWhiteSpace(target)
                && string.Equals(target, earlier, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsReplayLoadError(FileLoadException error) => string.Equals(Path.GetExtension(error.FileName), FileNameExtensions.ReplayFile, StringComparison.OrdinalIgnoreCase);

        private static void PrepareReplayLog(CommandLog log, string path, int startIndex)
        {
            try
            {
                log.PrepareManualReplay(startIndex);
            }
            catch (InvalidDataException error)
            {
                throw new FileLoadException("Could not prepare replay history.", path, error);
            }
        }

        private static async Task LoadReplayLogAsync(CommandLog log, string path, double clock, CancellationToken cancellationToken)
        {
            try
            {
                await log.LoadReplayHistoryAsync(path, clock, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                throw new FileLoadException("Could not load replay history.", path, error);
            }
        }

        /// <summary>
        /// Tests that ActivityRunner.exe can launch a specific activity or explore.
        /// </summary>
        private async ValueTask TestActivity(ProfileSelectionsModel profileSelections)
        {
            DateTime startTime = DateTime.Now;
#pragma warning disable CA2000 // Dispose objects before losing scope
            GameStateViewer3DTest exitGameState = new GameStateViewer3DTest();
#pragma warning restore CA2000 // Dispose objects before losing scope
            try
            {
                profileSelections.Log();
                await InitSimulator(Game.UserSettings, profileSelections, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
                Game.LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
                simulator.Start(Game.LoaderProcess.CancellationToken);
                InitializeViewer();
                Game.ReplaceState(exitGameState);
#pragma warning disable CA2000 // Dispose objects before losing scope
                Game.PushState(new GameStateViewer3D(Viewer));
#pragma warning restore CA2000 // Dispose objects before losing scope
                exitGameState.LoadTime = (DateTime.Now - startTime).TotalSeconds - Viewer.RealTime;
                exitGameState.Passed = true;
            }
#pragma warning disable CA1031 // Do not catch general exception types
            catch (Exception error) when (error is not OperationCanceledException || !Game.LoaderProcess.CancellationToken.IsCancellationRequested)
#pragma warning restore CA1031 // Do not catch general exception types
            {
                Game.ReplaceState(exitGameState);
            }
        }

        private void InitializeViewer()
        {
            Game.LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
            Viewer = new Viewer(simulator, Game);
            Game.LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
            Viewer.Initialize(preservePlayerTrainData: launchRequest is ActivityLaunchRequest.Journal journal
                && journal.Mode is ActivityLaunchRequest.JournalMode.ReplayFromPreviousSave or ActivityLaunchRequest.JournalMode.Continue);
            Game.LoaderProcess.CancellationToken.ThrowIfCancellationRequested();
        }

        #region Loading progress indication calculations

        private const int loadingSampleCount = 100;
        private string loadingDataKey;
        private string loadingDataFilePath;
        private long loadingBytesInitial;
        private DateTime loadingStart;
        private List<long> loadingBytesExpected;
        private List<long> loadingBytesActual;
        private TimeSpan loadingBytesSampleRate;
        private DateTime loadingNextSample = DateTime.MinValue;
        private float loadedPercent = -1f;

        private async ValueTask InitLoading(ProfileSelectionsModel profileSelections)
        {
            // Get the initial bytes; this is subtracted from all further uses of GetProcessBytesLoaded().
            loadingBytesInitial = GetProcessBytesLoaded();

            // We hash together all the appropriate arguments to the program as the key for the loading cache file.
            loadingDataKey = string.Join(" ",
                profileSelections.FolderName,
                profileSelections.RouteId,
                profileSelections.ActivityId,
                profileSelections.TimetableSet,
                profileSelections.TimetableName,
                profileSelections.TimetableTrain,
                //                profileSelections.GamePlayAction,
                //                profileSelections.ActivityType,
                profileSelections.GameSaveFile).ToUpperInvariant();
            LoadingProgressCacheEntry loadingData = null;
            loadingDataFilePath = null;
            try
            {
                loadingDataFilePath = RuntimeInfo.GetCacheFilePath("Load", loadingDataKey);
                loadingData = await LoadingProgressCacheFile.ReadAsync(loadingDataFilePath, loadingDataKey, loadingSampleCount, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("Unable to open the loading progress cache: {0}", error.Message);
            }

            loadingStart = DateTime.UtcNow;
            loadingBytesExpected = loadingData?.Samples.ToList() ?? (EnumerableExtension.PresetCollection<long>(100) as List<long>);
            loadingBytesActual = new List<long>(loadingSampleCount);
            // Using the cached loading time, pick a sample rate that will get us ~100 samples. Clamp to 100ms < x < 10,000ms.
            loadingBytesSampleRate = TimeSpan.FromMilliseconds(Math.Clamp((loadingData?.LoadingDuration.TotalMilliseconds) ?? 0 / loadingSampleCount, 100, 10000));
            loadingNextSample = loadingStart + loadingBytesSampleRate;
        }

        private void UpdateLoading()
        {
            if (loadingBytesActual == null)
                return;

            long bytes = GetProcessBytesLoaded() - loadingBytesInitial;

            // Negative indicates no progress data; this happens if the loaded bytes exceeds the cached maximum expected bytes.
            loadedPercent = -(float)(DateTime.UtcNow - loadingStart).TotalSeconds / 15;
            for (int i = 0; i < loadingSampleCount; i++)
            {
                // Find the first expected sample with more bytes. This means we're currently in the (i - 1) to (i) range.
                if (bytes <= loadingBytesExpected[i])
                {
                    // Calculate the position within the (i - 1) to (i) range using straight interpolation.
                    long expectedP = i == 0 ? 0 : loadingBytesExpected[i - 1];
                    long expectedC = loadingBytesExpected[i];
                    float index = i + (float)(bytes - expectedP) / (expectedC - expectedP);
                    loadedPercent = index / loadingSampleCount;
                    break;
                }
            }

            if (DateTime.UtcNow > loadingNextSample)
            {
                // Record a sample every time we should.
                loadingBytesActual.Add(bytes);
                loadingNextSample += loadingBytesSampleRate;
            }
        }

        private async ValueTask UninitLoading()
        {
            if (loadingDataKey == null)
                return;

            TimeSpan loadingTime = DateTime.UtcNow - loadingStart;
            long bytes = GetProcessBytesLoaded() - loadingBytesInitial;
            loadingBytesActual.Add(bytes);

            // Convert from N samples to 100 samples.
            long[] bytesActual = new long[loadingSampleCount];
            for (int i = 0; i < loadingSampleCount; i++)
            {
                float index = (float)(i + 1) / loadingSampleCount * (loadingBytesActual.Count - 1);
                double indexR = index - Math.Floor(index);
                bytesActual[i] = (int)(loadingBytesActual[(int)Math.Floor(index)] * indexR + loadingBytesActual[(int)Math.Ceiling(index)] * (1 - indexR));
            }

            long expected = loadingBytesExpected[loadingSampleCount - 1];
            long difference = bytes - expected;

            Trace.WriteLine($"Loader: Time       = {loadingTime:g} sec");
            Trace.WriteLine($"Loader: Expected   = {expected:N0} bytes");
            Trace.WriteLine($"Loader: Actual     = {bytes:N0} bytes");
            Trace.WriteLine($"Loader: Difference = {difference:N0} bytes ({(float)difference / expected:P1})");
            Trace.WriteLine(string.Empty);

            // Smoothly move all expected values towards actual values, by 10% each run. First run will just copy actual values.
            for (int i = 0; i < loadingSampleCount; i++)
                loadingBytesExpected[i] = loadingBytesExpected[i] > 0 ? loadingBytesExpected[i] * 9 / 10 + bytesActual[i] / 10 : bytesActual[i];

            if (loadingDataFilePath != null)
            {
                LoadingProgressCacheEntry loadingData = new LoadingProgressCacheEntry
                {
                    DataKey = loadingDataKey,
                    LoadingDuration = loadingTime,
                    Samples = loadingBytesExpected.ToImmutableArray(),
                };
                await LoadingProgressCacheFile.WriteAsync(loadingDataFilePath, loadingData, Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            }

            //releasing resources only needed during load
            //separatorLine = null;
            loadingBytesExpected = null;
            loadingBytesActual = null;
        }
        #endregion

        private async ValueTask InitSimulator(ProfileUserSettingsModel userSettings, ProfileSelectionsModel profileSelections, CancellationToken cancellationToken)
        {
            Task<ProfileKeyboardSettingsModel> keyboardSettingsTask = userSettings.Parent.LoadSettingsModel<ProfileKeyboardSettingsModel>(cancellationToken);
            Task<ProfileRailDriverSettingsModel> raildriverSettingsTask = userSettings.Parent.LoadSettingsModel<ProfileRailDriverSettingsModel>(cancellationToken);

            if (profileSelections.ActivityType == ActivityType.TimeTable)
            {
                FolderModel folderModel = await profileSelections.SelectedFolder(cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidDataException($"Content folder '{profileSelections.FolderName}' is not registered locally.");
                RouteModel routeModel = await folderModel.RouteModel(profileSelections.RouteId, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidDataException($"Route '{profileSelections.RouteId}' was not found in '{profileSelections.FolderName}'.");
                TimetableModel timetableModel = await routeModel.TimetableModel(profileSelections.TimetableSet, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidDataException($"Timetable '{profileSelections.TimetableSet}' was not found in route '{profileSelections.RouteId}'.");

                if (!string.IsNullOrEmpty(profileSelections.WeatherChanges))
                    Trace.WriteLine($"{"Weath Change",-12}= {profileSelections.WeatherChanges}");

                simulator = await Simulator.CreateAsync(userSettings, routeModel, cancellationToken).ConfigureAwait(false);
                simulator.SetTimetableOptions(timetableModel, $"{profileSelections.TimetableName}:{profileSelections.TimetableTrain}",
                    profileSelections.Season, profileSelections.Weather, profileSelections.WeatherChanges);
            }
            else
            {
                simulator = await ScenarioSimulatorFactory.CreateAsync(userSettings, profileSelections, cancellationToken).ConfigureAwait(false);
            }

            simulator.InitializeDrivingSession(profileSelections, null);
            simulator.ShortJournalRollover = shortJournalRollover;
            if (interimJournalCheckpoints && launchRequest is ActivityLaunchRequest.Gameplay
                && profileSelections.GamePlayAction == GamePlayAction.SingleplayerNewGame
                && profileSelections.ActivityType is ActivityType.Explorer or ActivityType.ExploreActivity && userSettings.RecoveryRecording)
                simulator.InterimCheckpointIntervalSeconds = 300;
            loadingScreen ??= new LoadingScreenPrimitive(Game);

            if (userSettings.MultiPlayer)
            {
                MultiPlayerManager.Start(userSettings.MultiplayerHost, userSettings.MultiplayerPort, userSettings.MultiplayerUser, "1234");
            }

            Game.UserSettings.KeyboardSettings = await keyboardSettingsTask.ConfigureAwait(false);
            Game.UserSettings.RailDriverSettings = await raildriverSettingsTask.ConfigureAwait(false);
        }

        private async Task<ProfileSelectionsModel> ResolveSelectionsFromCommandLine(ImmutableArray<string> args)
        {
            if (args.Length == 0) // just load the selections from current profile
            {
                return await Game.UserSettings.Parent.LoadSettingsModel<ProfileSelectionsModel>(Game.LoaderProcess.CancellationToken).ConfigureAwait(false);
            }

            List<IGrouping<bool, string>> groupedArguments = args.GroupBy(argumenType => argumenType.StartsWith('-') || argumenType.StartsWith('/')).ToList();
            List<string> optionsList = groupedArguments.Where(grouping => grouping.Key).SelectMany(grouping => grouping).Select(option => option[1..]).ToList();
            string[] parameters = groupedArguments.Where(grouping => !grouping.Key).SelectMany(grouping => grouping).ToArray();

            GamePlayAction actionType = GamePlayAction.None;
            ActivityType activityType = ActivityType.None;

            _ = optionsList.Where(argument => EnumExtension.GetValue(argument, out actionType)).FirstOrDefault();
            optionsList.RemoveAll(option => string.Equals(option, actionType.ToString(), StringComparison.OrdinalIgnoreCase));
            _ = optionsList.Where(argument => EnumExtension.GetValue(argument, out activityType)).FirstOrDefault();
            optionsList.RemoveAll(option => string.Equals(option, activityType.ToString(), StringComparison.OrdinalIgnoreCase));

            ProfileSelectionsModel NewGameFromParams(string[] parameters, GamePlayAction targetActionType, ActivityType targetActivityType)
            {
                if (targetActionType is not (GamePlayAction.SingleplayerNewGame or GamePlayAction.SinglePlayerTimetableGame or GamePlayAction.MultiplayerClientGame))
                    throw new InvalidCommandLineException($"Unexpected GamePlayAction {targetActionType} to start a new game.", parameters);

                ProfileSelectionsModel selectionsModel = new ProfileSelectionsModel()
                {
                    GamePlayAction = targetActionType,
                    ActivityType = targetActivityType,
                };

                switch (activityType)
                {
                    case ActivityType.Explorer:
                    case ActivityType.ExploreActivity:
                        selectionsModel.FolderName = parameters[0];
                        selectionsModel.RouteId = parameters[1];
                        selectionsModel.PathId = parameters[2];
                        selectionsModel.WagonSetId = parameters[3];

                        selectionsModel.StartTime = TimeOnly.TryParse(parameters[4], out TimeOnly startTime) ? startTime : TimeOnly.FromTimeSpan(TimeSpan.FromHours(12));
                        selectionsModel.Season = EnumExtension.GetValue(parameters[5], out SeasonType season) ? season : SeasonType.Summer;
                        selectionsModel.Weather = EnumExtension.GetValue(parameters[6], out WeatherType weather) ? weather : WeatherType.Clear;
                        break;
                    case ActivityType.TimeTable:
                        selectionsModel.FolderName = parameters[0];
                        selectionsModel.RouteId = parameters[1];
                        selectionsModel.TimetableSet = parameters[2];
                        selectionsModel.TimetableName = parameters[3];
                        selectionsModel.TimetableTrain = parameters[4];

                        selectionsModel.TimetableDay = EnumExtension.GetValue(parameters[5], out DayOfWeek weekday) ? weekday : DayOfWeek.Monday;
                        selectionsModel.Season = EnumExtension.GetValue(parameters[6], out season) ? season : SeasonType.Summer;
                        selectionsModel.Weather = EnumExtension.GetValue(parameters[7], out weather) ? weather : WeatherType.Clear;
                        if (parameters.Length > 8)
                            selectionsModel.WeatherChanges = parameters[8];
                        break;
                    case ActivityType.Activity:
                        selectionsModel.FolderName = parameters[0];
                        selectionsModel.RouteId = parameters[1];
                        selectionsModel.ActivityId = parameters[2];
                        break;
                }
                return selectionsModel;
            }

            ProfileSelectionsModel profileSelections = null;
            string[] selectionElements;
            switch (actionType)
            {
                case GamePlayAction.SingleplayerNewGame:
                case GamePlayAction.SinglePlayerTimetableGame:
                case GamePlayAction.None:
                    switch (activityType)
                    {
                        case ActivityType.Explorer:
                        case ActivityType.ExploreActivity:
                            if ((selectionElements = parameters).Length == 7 ||
                                parameters.Length == 4 && (selectionElements = parameters[0].Split(separatorChars, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))?.Length == 4 &&
                                (selectionElements = new List<string>(selectionElements).Concat(parameters[1..]).ToArray()).Length == 7)
                            {
                                profileSelections = NewGameFromParams(selectionElements, GamePlayAction.SingleplayerNewGame, activityType);
                            }
                            else
                                throw new InvalidCommandLineException($"Mode '{activityType}' needs 4 argument: \"Folder\\Route\\Path\\WagonSet\" StartTime (HH:MM) Season (Spring, Summer, Autumn, Winter) Weather (Clear, Rain, Snow). " +
                                    $"Alternatively 7 arguments with \"Folder\" \"Route\" \"Path\" \"WagonSet\" provided individually.", parameters);
                            break;
                        case ActivityType.TimeTable:

                            if ((selectionElements = parameters).Length >= 8 ||
                                parameters.Length >= 4 && (selectionElements = parameters[0].Split(separatorChars, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))?.Length == 5 &&
                                (selectionElements = new List<string>(selectionElements).Concat(parameters[1..]).ToArray()).Length >= 8)
                            {
                                profileSelections = NewGameFromParams(selectionElements, GamePlayAction.SinglePlayerTimetableGame, ActivityType.TimeTable);
                            }
                            else
                                throw new InvalidCommandLineException($"Mode '{activityType}' needs 4 (optional 5) argument: \"Folder\\Route\\Timetable\\TimetableName\\TrainName\" Day (Monday - Sunday) Season (Spring, Summer, Autumn, Winter) Weather (Clear, Rain, Snow) [optional] WeatherChanges." +
                                    $"Alternatively 8 (optional 9) arguments with \"Folder\" \"Route\" \"Timetable\" \"TimetableName\" \"TrainName\" provided individually.", parameters);
                            break;
                        case ActivityType.Activity:
                        case ActivityType.None:
                            //expect 3 parameters, to be the name of the folder, route and the activity, or one path-like parameter separated by path-separator chat folder\route\activity
                            if ((selectionElements = parameters).Length == 3 || parameters.Length == 1 && (selectionElements = parameters[0].Split(separatorChars, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))?.Length == 3)
                            {
                                profileSelections = NewGameFromParams(selectionElements, GamePlayAction.SingleplayerNewGame, ActivityType.Activity);
                            }
                            else
                                throw new InvalidCommandLineException($"Mode '{activityType}' needs 1 argument: \"Folder\\Route\\Activity\" or 3 arguments \"Folder\" \"Route\" \"Activity\".", parameters);
                            break;
                    }
                    break;
                case GamePlayAction.MultiplayerClientGame:
                    break;
                case GamePlayAction.SingleplayerResume:
                case GamePlayAction.SingleplayerReplay:
                case GamePlayAction.SingleplayerReplayFromSave:
                case GamePlayAction.SinglePlayerResumeTimetableGame:
                case GamePlayAction.MultiplayerClientResumeSave:
                    //optional 1 parameters about save file name
                    profileSelections = new ProfileSelectionsModel()
                    {
                        GamePlayAction = actionType,
                        GameSaveFile = SaveFileResolver.ResolveLaunchSave(RuntimeInfo.UserDataFolder, parameters?.Length == 1 ? parameters[0] : string.Empty,
                            includeDedicatedFolder: false)
                    };
                    break;
                default:
                    throw new InvalidCommandLineException("Invalid combination of command line arguments.", parameters);

            }

            return profileSelections;
        }

        private static long GetProcessBytesLoaded()
        {
            return NativeMethods.GetProcessIoCounters(Process.GetCurrentProcess().Handle, out NativeStructs.IO_COUNTERS counters)
                ? (long)counters.ReadTransferCount
                : 0;
        }

        [GeneratedRegex("'([^']+)'")]
        private static partial Regex filenameRegex();
    }
}
