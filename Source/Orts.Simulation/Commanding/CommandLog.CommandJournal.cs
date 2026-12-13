using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private PeriodicCommandJournal periodicCommandJournal;
        private CommandJournalRecording commandJournalRecording;
        private ProfileSelectionsModel commandJournalSelections;
        private Func<bool> commandJournalTargetsMatch;
        private double periodicCommandClock;
        private double? periodicNativeClock;

        private CommandJournalStopReason? CommandJournalFailure => periodicCommandJournal?.Failure;

        private bool PeriodicCommandJournalActive => periodicCommandJournal != null && !periodicCommandJournal.Stopped;
        private bool PeriodicCommandJournalAcceptingInputs => PeriodicCommandJournalActive && !CommandJournalFailure.HasValue;

        /// <summary>Starts command journal recording while the simulation is idle.</summary>
        /// <remarks>Serialize recording lifecycle calls and await startup before handing the simulator to the updater.</remarks>
        public Task<CommandJournalRecording> StartCommandJournalRecordingAsync(string journalPath, Guid sessionId, Guid baselineId, CancellationToken cancellationToken) =>
            StartCommandJournalRecordingCoreAsync(journalPath, null, sessionId, baselineId, null, null, default, cancellationToken);

        /// <summary>Publishes a native Explore startup baseline and starts recording from that boundary.</summary>
        /// <remarks>Call after starting the simulator, and await completion before any live input or updates. Serialize lifecycle calls.</remarks>
        public Task<CommandJournalRecording> StartRecoverableCommandJournalRecordingAsync(string journalPath, string baselinePath, Guid sessionId, Guid baselineId, ProfileSelectionsModel profileSelections, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (string fullJournalPath, string fullBaselinePath) = ResolveCommandJournalPair(journalPath, baselinePath);
            return StartCommandJournalRecordingCoreAsync(fullJournalPath, fullBaselinePath, sessionId, baselineId,
                JournalSegmentBaseline.DetachSelections(profileSelections), null, default, cancellationToken);
        }

        /// <summary>Drains a recoverable Explore recording and starts a new segment at the same simulation boundary.</summary>
        /// <remarks>
        /// Hold exclusive simulation access (including input and other journal lifecycle calls) until this task completes.
        /// Requires an idle built-in train brake and independent brake (if fitted and built-in),
        /// a snapshot-ready standalone throttle (if fitted), and two new paths.
        /// Once the drain starts it cannot be canceled.
        /// On failure or cancellation, inspect <see cref="CommandJournalRecording.RecordingActive"/> on the old handle:
        /// a closed recording is not restarted. The predecessor files are not removed or replaced.
        /// </remarks>
        public async Task<CommandJournalRecording> HandoffCommandJournalRecordingAsync(CommandJournalRecording current, string journalPath,
            string baselinePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(current);
            if (!ReferenceEquals(current, commandJournalRecording) || !current.RecordingActive || commandJournalSelections == null)
                throw new InvalidOperationException("Only the active recoverable recording can be handed off.");
            PeriodicCommandJournal previous = periodicCommandJournal;

            if (!previous.CanAddRetainedPair)
                throw new InvalidOperationException("The retained command journal segment limit has been reached.");

            (string fullJournalPath, string fullBaselinePath) = ResolveCommandJournalPair(journalPath, baselinePath);
            RequireSnapshotReadyJournalCabControls(GetIdleBrakeJournalTarget(true, true));
            double clock = Simulator.ClockTime;
            CommandJournalDrainResult drain = await current.StopAsync().ConfigureAwait(false);

            if (!drain.CompletedCleanly)
                throw new IOException($"The previous journal did not drain cleanly; unacknowledged inputs: {drain.UnacknowledgedInputCount}.");

            cancellationToken.ThrowIfCancellationRequested();
            (JournalPredecessor predecessor, RetainedJournalUsage usage) = previous.GetDrainedBoundary(clock);

            return Simulator.ClockTime != clock
                ? throw new InvalidOperationException("The simulation moved while the previous journal was being drained.")
                : await StartCommandJournalRecordingCoreAsync(fullJournalPath, fullBaselinePath, previous.SessionId, Guid.NewGuid(),
                commandJournalSelections, predecessor, usage, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Ends recovery playback and starts an independent recording at the recovered boundary.</summary>
        /// <remarks>
        /// Invoke only after the caller has accepted live takeover. Hold exclusive simulation access until completion;
        /// apply the triggering live input afterwards, once. If publication fails after takeover, live play may continue
        /// without recording. The original recovery artifacts are never modified.
        /// </remarks>
        public Task<CommandJournalRecording> BranchRecoveredCommandJournalAsync(string journalPath, string baselinePath, Guid sessionId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReplayCutoff || recoveryBranchSelections == null)
                throw new InvalidOperationException("Branch recording requires a recovered journal at its cutoff.");

            (string fullJournalPath, string fullBaselinePath) = ResolveCommandJournalPair(journalPath, baselinePath);
            ProfileSelectionsModel selections = recoveryBranchSelections;
            TakeOverReplay();
            return StartCommandJournalRecordingCoreAsync(fullJournalPath, fullBaselinePath, sessionId, Guid.NewGuid(),
                selections, null, default, cancellationToken);
        }

        private static (string JournalPath, string BaselinePath) ResolveCommandJournalPair(string journalPath, string baselinePath)
        {
            string fullJournalPath = Path.GetFullPath(journalPath);
            string fullBaselinePath = JournalSegmentBaseline.ResolvePath(baselinePath);
            if (string.Equals(fullJournalPath, fullBaselinePath, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The journal and baseline must use different files.", nameof(baselinePath));
            return (fullJournalPath, fullBaselinePath);
        }

        private async Task<CommandJournalRecording> StartCommandJournalRecordingCoreAsync(string journalPath, string baselinePath, Guid sessionId, Guid baselineId, 
            ProfileSelectionsModel profileSelections, JournalPredecessor predecessor, RetainedJournalUsage priorUsage, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (Action confirmBaseline, Func<bool> targetsMatch) = PrepareCommandJournalCapture(baselinePath != null);
            double clock = Simulator.ClockTime;
            JournalSegmentBaseline baseline = null;
            if (baselinePath != null)
            {
                if (!JournalSegmentBaseline.MatchesExploreSelections(Simulator, profileSelections))
                    throw new InvalidOperationException("Launch selections do not match the initialized Explore route and path.");
                ScriptedBrakeController engineBrake = Simulator.PlayerLocomotive.EngineBrakeController;
                TrainBrakeMotionState engineBrakeMotion = engineBrake?.BuiltInEngineBrake == true ? engineBrake.CaptureJournalEngineBrakeMotion() : null;
                SimulatorSaveState snapshot = await Simulator.Snapshot().ConfigureAwait(false);
                baseline = new JournalSegmentBaseline(sessionId, baselineId, clock, Simulator.RouteModel.Hierarchy(), Simulator.PathName,
                    Simulator.InitialLocation, profileSelections, snapshot, engineBrakeMotion);
                ConfirmStartupBoundary();
            }

            FileStream stream = null;
            bool baselinePublished = false;
            try
            {
                stream = new FileStream(journalPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous);
                if (baseline != null)
                {
                    byte[] header = predecessor == null
                        ? RecoveryBaselineHeaderCodec.Encode(sessionId, baseline.ProfileSelections, Simulator.UserSettings.Name, Simulator.RouteModel.Name, Simulator.PlayerPath?.Name, Simulator.ExploreConsistName)
                        : RecoveryBaselineHeaderCodec.EncodeWithoutSummary();
                    await baseline.PublishAsync(baselinePath, header, cancellationToken).ConfigureAwait(false);
                    baselinePublished = true;
                    ConfirmStartupBoundary();
                }
                PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, baselineId, clock, predecessor, priorUsage, TimeProvider.System, cancellationToken).ConfigureAwait(false);
                ConfirmStartupBoundary();
                CommandJournalRecording recording = new CommandJournalRecording(journal, () => StopCommandJournalRecordingAsync(journal));
                commandJournalTargetsMatch = targetsMatch;
                periodicCommandClock = clock;
                periodicCommandJournal = journal;
                commandJournalRecording = recording;
                commandJournalSelections = profileSelections;
                stream = null;
                return recording;
            }
            finally
            {
                if (stream != null)
                {
                    try
                    {
                        await stream.DisposeAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        if (baseline != null)
                        {
                            RemoveFailedStartupArtifact(journalPath);
                            if (baselinePublished)
                                RemoveFailedStartupArtifact(baselinePath);
                        }
                    }
                }
            }

            void ConfirmStartupBoundary()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (clock != Simulator.ClockTime)
                    throw new InvalidOperationException("The simulation moved while the command journal baseline was being initialized.");
                confirmBaseline();
            }
        }

        private static void RemoveFailedStartupArtifact(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not remove incomplete command journal startup artifact '{path}': {error.Message}");
            }
        }

        private Task<CommandJournalStopResult> StopCommandJournalRecordingAsync(PeriodicCommandJournal journal)
        {
            ObservePeriodicCommandBoundary(periodicCommandClock);
            return journal.StopAsync(periodicCommandClock);
        }

        private void ObservePeriodicCommandBoundary(double expectedClock)
        {
            if (!PeriodicCommandJournalAcceptingInputs)
                return;
            if (MultiPlayerManager.IsMultiPlayer() || Simulator.TimetableMode || Simulator.ActivityRun != null)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
            else if (!commandJournalTargetsMatch())
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.TargetChanged);
            else if (!double.IsFinite(Simulator.ClockTime) || Simulator.ClockTime != expectedClock)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.ClockDiscontinuity);
        }

        internal void InvalidatePeriodicCommandJournal(CommandJournalStopReason reason) => periodicCommandJournal?.Invalidate(reason);

        internal void InvalidatePeriodicCommandJournal(CommandJournalStopReason reason, string command) => periodicCommandJournal?.Invalidate(reason, command);

        private void ObservePeriodicJournalInputBoundary() => ObservePeriodicCommandBoundary(periodicNativeClock ?? periodicCommandClock);

        private void RecordPeriodicJournalInput(IJournalInput input) => periodicCommandJournal.Record(input);

        private bool IsOriginalExploreLocomotive(MSTSLocomotive locomotive) => locomotive != null
            && ReferenceEquals(locomotive, Simulator.PlayerLocomotive)
            && ReferenceEquals(locomotive, Simulator.OriginalPlayerTrain?.LeadLocomotive)
            && !Simulator.TimetableMode && Simulator.ActivityRun == null && !MultiPlayerManager.IsMultiPlayer();

        internal bool SupportsRecordedThrottle(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive) && locomotive.StandaloneJournalThrottleAvailable;

        internal bool SupportsRecordedReverser(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive) && locomotive is not MSTSSteamLocomotive;

        internal bool SupportsRecordedEngineBrake(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.CruiseControl == null && locomotive.EngineBrakeController?.BuiltInEngineBrake == true;

        internal bool SupportsRecordedDynamicBrake(MSTSLocomotive locomotive) => IsOriginalExploreLocomotive(locomotive)
            && locomotive.StandaloneJournalDynamicBrakeAvailable;

        private bool CanReplayThrottle(MSTSLocomotive locomotive) => SupportsRecordedThrottle(locomotive) && locomotive.ThrottleController.UpdateValue == 0;

        internal void RecordLiveThrottleKey(MSTSLocomotive locomotive, bool increase, bool pressed) =>
            RecordLiveDiscreteCabInput(locomotive, double.IsFinite(Simulator.ClockTime) ? new ThrottleKeyInput(Simulator.ClockTime, increase, pressed) : null, nameof(RecordLiveThrottleKey));

        internal void RecordLiveThrottleToZero(MSTSLocomotive locomotive) =>
            RecordLiveDiscreteCabInput(locomotive, double.IsFinite(Simulator.ClockTime) ? new ThrottleToZeroInput(Simulator.ClockTime) : null, nameof(RecordLiveThrottleToZero));

        internal void RecordLiveReverserStep(MSTSLocomotive locomotive, MidpointDirection direction) =>
            RecordLiveDiscreteCabInput(locomotive, double.IsFinite(Simulator.ClockTime) ? new ReverserStepInput(Simulator.ClockTime, direction) : null, nameof(RecordLiveReverserStep));

        internal void RecordLiveEngineBrakeKey(MSTSLocomotive locomotive, bool increase, bool pressed) =>
            RecordLiveDiscreteCabInput(locomotive, double.IsFinite(Simulator.ClockTime) ? new EngineBrakeKeyInput(Simulator.ClockTime, increase, pressed) : null, nameof(RecordLiveEngineBrakeKey));

        internal void RecordLiveDynamicBrakeKey(MSTSLocomotive locomotive, bool increase, bool pressed) =>
            RecordLiveDiscreteCabInput(locomotive, double.IsFinite(Simulator.ClockTime) ? new DynamicBrakeKeyInput(Simulator.ClockTime, increase, pressed) : null, nameof(RecordLiveDynamicBrakeKey));

        private void RecordLiveDiscreteCabInput(MSTSLocomotive locomotive, IJournalInput input, string command)
        {
            if (executingReplay)
                return;

            if (input == null)
            {
                MarkReplayHistoryUnavailable(command);
                CapturePeriodicCabInput(locomotive, true, false, null, command);
                return;
            }

            RecordAppliedReplayEntry(input);
            CapturePeriodicCabInput(locomotive, true, true, input, command);
        }

        internal void RecordLiveThrottlePercent(MSTSLocomotive locomotive, float percent)
        {
            if (executingReplay)
                return;

            bool supported = CanReplayThrottle(locomotive);
            bool valid = float.IsFinite(percent) && percent is >= 0 and <= 100 && double.IsFinite(Simulator.ClockTime);
            if (supported && valid)
                RecordAppliedReplayEntry(new ReplayThrottlePercentInput(Simulator.ClockTime, percent));
            else
                MarkManualHistoryIncomplete();
            CapturePeriodicCabInput(locomotive, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                ? new JournalThrottlePercentInput(Simulator.ClockTime, percent) : null, nameof(RecordLiveThrottlePercent));
        }

        private void CapturePeriodicCabInput(MSTSLocomotive locomotive, bool supported, bool valid, IJournalInput input, string command)
        {
            brakeJournalRecording?.Invalidate("The brake-only recorder cannot capture this cab input.");
            if (!PeriodicCommandJournalAcceptingInputs)
                return;
            ObservePeriodicJournalInputBoundary();
            if (!PeriodicCommandJournalAcceptingInputs)
                return;
            if (commandJournalSelections == null || !ReferenceEquals(locomotive, periodicBrakeLocomotive)
                || !supported)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, command);
            else if (!valid)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.InvalidInput, command);
            else
                RecordPeriodicJournalInput(input);
        }

        private static void RequireSnapshotReadyJournalCabControls(MSTSLocomotive locomotive)
        {
            if (locomotive.StandaloneJournalThrottleAvailable && (locomotive.ThrottleController.UpdateValue != 0
                || !float.IsFinite(locomotive.ThrottleController.CurrentValue)
                || locomotive.ThrottleController.CurrentValue != locomotive.ThrottleController.IntermediateValue))
                throw new InvalidOperationException("A journal baseline requires a settled standalone throttle controller.");
            if (locomotive.EngineBrakeController is ScriptedBrakeController engineBrake && engineBrake.BuiltInEngineBrake
                && (engineBrake.UpdateValue != 0 || !float.IsFinite(engineBrake.CurrentValue) || !float.IsFinite(engineBrake.IntermediateValue)))
                throw new InvalidOperationException("A journal baseline requires a settled independent brake controller.");
            if (locomotive.StandaloneJournalDynamicBrakeAvailable && !locomotive.DynamicBrakeReadyForJournalBaseline)
                throw new InvalidOperationException("A journal baseline requires the standalone dynamic brake to be fully off.");
        }

        private void AdvancePeriodicJournalStep(double elapsedClockSeconds, double expectedClock, Action<double> nativeStep)
        {
            if (!PeriodicCommandJournalActive)
            {
                nativeStep(elapsedClockSeconds);
                return;
            }

            periodicNativeClock = expectedClock;
            try
            {
                nativeStep(elapsedClockSeconds);
            }
            catch
            {
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
                throw;
            }
            finally
            {
                periodicNativeClock = null;
            }
        }

        private void CommitPeriodicJournalBoundary(double expectedClock)
        {
            ObservePeriodicCommandBoundary(expectedClock);
            if (periodicCommandJournal != null && !CommandJournalFailure.HasValue)
                periodicCommandClock = expectedClock;
            periodicCommandJournal?.CommitAtBoundary(periodicCommandClock);
        }
    }
}