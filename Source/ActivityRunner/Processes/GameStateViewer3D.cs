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

// This file is the responsibility of the 3D & Environment Team. 

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.Debugging;
using Orts.Simulation;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.World;

namespace Orts.ActivityRunner.Processes
{
    internal sealed class GameStateViewer3D : GameState
    {
        internal readonly Viewer Viewer;
        private readonly Lock saveRequestLock = new Lock();
        private readonly List<Task> pendingTimelinePublications = [];
        private TaskCompletionSource<Task> pendingSave;
        private bool saveRequestsClosed;
        private Task activeSave = Task.CompletedTask;
        internal bool SaveInProgress => !Volatile.Read(ref activeSave).IsCompleted;
        private bool firstFrame = true;
        private readonly bool visibleCheckpointPlayback;
        private bool holdExactContinue;
        private RenderFrame checkpointStartFrame;
        private volatile bool checkpointStartRendered;
        internal bool CanUpdateInputComponents => !visibleCheckpointPlayback || checkpointStartRendered;
        private int profileFrames;

        private double lastLoadRealTime;
        private double lastTotalRealSeconds = -1;
        private readonly double[] averageElapsedRealTime = new double[10];
        private int averageElapsedRealTimeIndex;


        public GameStateViewer3D(Viewer viewer)
            : this(viewer, false, false)
        {
        }

        internal GameStateViewer3D(Viewer viewer, bool recoveredCommandJournal, bool visibleCheckpointPlayback)
            : this(viewer, recoveredCommandJournal, visibleCheckpointPlayback, false)
        {
        }

        internal GameStateViewer3D(Viewer viewer, bool recoveredCommandJournal, bool visibleCheckpointPlayback, bool exactContinue)
        {
            Viewer = viewer ?? throw new ArgumentNullException(nameof(viewer));
            this.visibleCheckpointPlayback = visibleCheckpointPlayback;
            holdExactContinue = exactContinue;
            if (visibleCheckpointPlayback)
                Viewer.InitReplay();
            else if (recoveredCommandJournal)
                Viewer.PrepareCommandJournalTakeover();
            else
                Viewer.Pause(exactContinue || viewer.UserSettings.PauseAtStart);
        }

        internal override void BeginRender(RenderFrame frame)
        {
            // Do this here (instead of RenderProcess) because we only want to measure/time the running game.
            if (Game.UserSettings.Profiling)
                if (Game.UserSettings.ProfilingFrameCount > 0 && ++profileFrames > Game.UserSettings.ProfilingFrameCount || Game.UserSettings.ProfilingTime > 0 && Viewer?.RealTime >= Game.UserSettings.ProfilingTime)
                    Game.PopState();

            if (firstFrame)
            {
                // Turn off the 10FPS fixed-time-step and return to running as fast as we can.
                Game.IsFixedTimeStep = false;
                Game.InactiveSleepTime = TimeSpan.Zero;

                // We must create these forms on the main thread (Render) or they won't pump events correctly.

                Program.SoundDebugForm = new SoundDebugForm(Viewer);
                Program.SoundDebugForm.Hide();
                Viewer.SoundDebugFormEnabled = false;

                firstFrame = false;
            }
            Viewer.BeginRender(frame);
        }

        internal override void EndRender(RenderFrame frame)
        {
            Viewer.EndRender(frame);
            if (ReferenceEquals(frame, Volatile.Read(ref checkpointStartFrame)))
                checkpointStartRendered = true;
        }

        internal override void Update(RenderFrame frame, GameTime gameTime)
        {
            double totalRealSeconds = gameTime.TotalGameTime.TotalSeconds;
            // Every 250ms, check for new things to load and kick off the loader.
            if (lastLoadRealTime + 0.25 < totalRealSeconds && Game.LoaderProcess.Finished)
            {
                lastLoadRealTime = totalRealSeconds;
                Viewer.World.LoadPrep();
                Game.LoaderProcess.TriggerUpdate(gameTime);
            }

            // The first time we update, the TotalRealSeconds will be ~time
            // taken to load everything. We'd rather not skip that far through
            // the simulation so the first time we deliberately have an
            // elapsed real and clock time of 0.0s.
            if (lastTotalRealSeconds == -1)
                lastTotalRealSeconds = totalRealSeconds;
            // We would like to avoid any large jumps in the simulation, so
            // this is a 4FPS minimum, 250ms maximum update time.
            else if (totalRealSeconds - lastTotalRealSeconds > 0.25f)
                lastTotalRealSeconds = totalRealSeconds;

            double elapsedRealTime = totalRealSeconds - lastTotalRealSeconds;
            lastTotalRealSeconds = totalRealSeconds;

            if (elapsedRealTime > 0)
            {
                // Store the elapsed real time, but also loop through overwriting any blank entries.
                do
                {
                    averageElapsedRealTime[averageElapsedRealTimeIndex] = elapsedRealTime;
                    averageElapsedRealTimeIndex = (averageElapsedRealTimeIndex + 1) % averageElapsedRealTime.Length;
                } while (averageElapsedRealTime[averageElapsedRealTimeIndex] == 0);

                // Elapsed real time is now the average.
                elapsedRealTime = 0;
                for (int i = 0; i < averageElapsedRealTime.Length; i++)
                    elapsedRealTime += averageElapsedRealTime[i] / averageElapsedRealTime.Length;
            }

            bool advanceSimulation = CanUpdateInputComponents;
            try
            {
                Viewer.Update(frame, elapsedRealTime, advanceSimulation, holdExactContinue);
                holdExactContinue &= Viewer.Simulator.GamePaused;
            }
            catch (Exception error) when (visibleCheckpointPlayback && Viewer.Log.Status == ReplayPlaybackState.Failed
                && error is IOException or InvalidDataException or InvalidOperationException)
            {
                Trace.TraceError($"Command journal replay failed during playback: {error}");
                if (Game.UserSettings.ErrorDialogEnabled)
                    MessageBox.Show(Viewer.Catalog.GetString("Replay stopped before the selected save. You can still resume a valid game save."), $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = -1;
                Game.RequestSessionExit();
                return;
            }
            if (!advanceSimulation)
                Interlocked.CompareExchange(ref checkpointStartFrame, frame, null);
            StartPendingSave();
        }

        internal override Task Load()
        {
            Viewer.Load();
            return base.Load();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Task saveToFinish;
                lock (saveRequestLock)
                {
                    saveRequestsClosed = true;
                    if (pendingSave != null)
                    {
                        Trace.TraceWarning("Manual save request was not captured before the game closed.");
                        pendingSave.SetResult(Task.CompletedTask);
                        pendingSave = null;
                    }
                    saveToFinish = activeSave;
                }
                try
                {
                    saveToFinish.GetAwaiter().GetResult();
                    // GameHost has already drained the journal before removing this state.
                    Task.WhenAll(pendingTimelinePublications).GetAwaiter().GetResult();
                }
                finally
                {
                    Viewer.Terminate();
                    Simulator.Instance.Stop();
                    Program.SoundDebugForm?.Dispose();
                }
            }
            base.Dispose(disposing);
        }

        internal override Task Save()
        {
            lock (saveRequestLock)
            {
                if (saveRequestsClosed)
                {
                    Trace.TraceWarning("Manual save request was rejected because the game closed.");
                    return Task.CompletedTask;
                }

                pendingSave ??= new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
                return pendingSave.Task.Unwrap();
            }
        }

        private void StartPendingSave()
        {
            TaskCompletionSource<Task> request;
            lock (saveRequestLock)
            {
                if (saveRequestsClosed || pendingSave == null || SaveInProgress)
                    return;
                request = pendingSave;
                pendingSave = null;
                Volatile.Write(ref activeSave, request.Task.Unwrap());
            }

            request.SetResult(SaveGameAsync());
        }

        private async Task SaveGameAsync()
        {
            Simulator simulator = Simulator.Instance;
            if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.IsServer())
                return; //no save for multiplayer sessions yet

            if (ContainerHandlingStation.ActiveOperations)
            // don't save if performing a container load/unload
            {
                Simulator.Instance.Confirmer.Message(ConfirmLevel.Warning, Viewer.Catalog.GetString("Game save is not allowed during container load/unload"));
                return;
            }

            if (simulator.HasUncapturableTimetableTurntable)
            {
                simulator.Confirmer.Message(ConfirmLevel.Warning, Viewer.Catalog.GetString("Game save is not available while a timetable turntable lacks train position data."));
                return;
            }

            // Prefix with the activity filename so that, when resuming from the Menu.exe, we can quickly find those Saves 
            // that are likely to match the previously chosen route and activity.
            // Append the current date and time, so that each file is unique.
            // This is the "sortable" date format, ISO 8601, but with "." in place of the ":" which are not valid in filenames.
            Guid checkpointId = Guid.NewGuid();
            string fileStem = $"{simulator.SavePointName()} {checkpointId:N}";
            string savePath = Path.Combine(RuntimeInfo.UserDataFolder, fileStem + FileNameExtensions.SaveFile);

            Viewer.PrepareSave(fileStem);
            // Keep the updater at this native boundary through snapshot and marker capture, even if a provider yields.
            GameSaveState saveState = Snapshot().AsTask().GetAwaiter().GetResult();
            Task<bool> markerDurability = simulator.Log.CaptureDurableJournalSaveMarkerAsync(checkpointId);
            Guid? recoverySessionId = Viewer.RecoverySessionId;
            bool journalOnlyReplay = simulator.Log.JournalOnlyReplay;

            PendingReplaySave replaySave = null;
            Exception replayError = null;
            try
            {
                if (!journalOnlyReplay)
                {
                    if (Viewer.Camera.HasActiveCameraGesture)
                        throw new NotSupportedException("This replay format cannot publish an unfinished camera gesture.");
                    replaySave = simulator.Log.CaptureReplaySave(Path.ChangeExtension(savePath, FileNameExtensions.ReplayFile), saveState.Payload.Simulator.ClockTime);
                }
            }
            catch (Exception error) when (error is InvalidDataException or NotSupportedException or ArgumentException)
            {
                replayError = error;
            }

            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            Task<bool> timelinePublication = Task.FromResult(false);
            try
            {
                if (recoverySessionId.HasValue)
                    timelinePublication = await GameSaveFile.PublishNewWithTimelineAsync(savePath, saveState, recoverySessionId.Value, checkpointId,
                        markerDurability, CancellationToken.None).ConfigureAwait(false);
                else
                    await GameSaveFile.PublishNewAsync(savePath, saveState, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Trace.TraceWarning($"Game save failed for {fileStem}: {error}");
                simulator.Confirmer.Message(ConfirmLevel.Warning, Viewer.Catalog.GetString("Could not save the game."));
                return;
            }

            try
            {
                if (replaySave != null)
                    await replaySave.PublishAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                replayError = error;
            }
            if (replayError != null)
                Trace.TraceWarning($"Replay not saved for {fileStem}: {replayError}");
            pendingTimelinePublications.RemoveAll(static task => task.IsCompletedSuccessfully);
            pendingTimelinePublications.Add(ReportReplayAvailabilityAsync());

            // Copy the logfile to the save folder
            string logName = Path.Combine(RuntimeInfo.UserDataFolder, fileStem + FileNameExtensions.TextReport);

            string logFileName = FreeTrainSimulator.Common.Logging.ApplicationSession.Current?.LogPath;

            if (Game.UserSettings.LogLevel != TraceEventType.Critical && File.Exists(logFileName))
            {
                try
                {
                    Trace.Flush();
                    foreach (TraceListener listener in Trace.Listeners)
                        listener.Flush();
                    File.Copy(logFileName, logName, overwrite: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Could not copy the log for save {fileStem}: {error}");
                }
            }

            async Task ReportReplayAvailabilityAsync()
            {
                bool markerLinked = await timelinePublication.ConfigureAwait(false);
                if ((journalOnlyReplay || replayError != null) && !markerLinked)
                    simulator.Confirmer.Message(ConfirmLevel.Warning, Viewer.Catalog.GetString("Game saved, but replay is unavailable for this save."));
            }
        }

        public override async ValueTask<GameSaveState> Snapshot()
        {
            Simulator simulator = Simulator.Instance;
            ActivityEvaluationState evaluation = await ActivityEvaluation.Instance.Snapshot().ConfigureAwait(false);

            GameSaveHeader metadata = new GameSaveHeader
            {
                GameVersion = VersionInfo.Version,
                Route = simulator.RouteModel.Id,
                Path = simulator.PathName,
                GameTime = simulator.GameTime,
                RealSaveTime = DateTime.UtcNow,
                MultiplayerGame = MultiPlayerManager.IsMultiPlayer(),
                InitialLocation = simulator.InitialLocation,
                PlayerLocation = simulator.Trains[0].FrontLocation,
                DebriefEvaluation = evaluation != null,
                DrivingSession = simulator.DrivingSession,
            };
            GameSavePayload payload = new GameSavePayload
            {
                ProfileSelections = profileSelections,
                Evaluation = evaluation,
                Viewer = await Viewer.Snapshot().ConfigureAwait(false),
                Simulator = await simulator.Snapshot().ConfigureAwait(false),
            };
            return new GameSaveState { Metadata = metadata, Payload = payload };
        }
    }
}
