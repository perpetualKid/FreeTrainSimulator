using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private BrakeJournalRecording brakeJournalRecording;
        private JournalPlaybackState journalPlayback;
        private MSTSLocomotive periodicBrakeLocomotive;
        private EndOfTrainDevice periodicEndOfTrainDevice;
        private int periodicEndOfTrainCarCount;

        private (Action ConfirmBaseline, Func<bool> TargetsMatch, Action<MSTSLocomotive> Rebind) PrepareCommandJournalCapture(bool recoverable, bool activityRunExpected)
        {
            MSTSLocomotive locomotive = GetIdleBrakeJournalTarget(true);
            if (recoverable)
                RequireSnapshotReadyJournalCabControls(locomotive);
            if (Simulator.TimetableMode || (Simulator.ActivityRun != null) != activityRunExpected || Simulator.OriginalPlayerTrain?.LeadLocomotive != locomotive)
                throw new InvalidOperationException("Periodic brake journaling requires the original player locomotive in an admitted single-player driving mode.");
            ScriptedBrakeController controller = locomotive.TrainBrakeController;
            MSTSNotchController throttleController = locomotive.ThrottleController;
            ScriptedBrakeController engineBrakeController = locomotive.EngineBrakeController;
            ScriptedBrakeController brakemanBrakeController = locomotive.BrakemanBrakeController;
            MSTSNotchController dynamicBrakeController = locomotive.DynamicBrakeController;
            Train train = locomotive.Train;
            EndOfTrainDevice initialEndOfTrain = train.EndOfTrainDevice;
            int initialCarCount = train.Cars.Count;
            return (ConfirmBaseline, TargetsMatch, Rebind);

            void Rebind(MSTSLocomotive target)
            {
                locomotive = periodicBrakeLocomotive = target;
                controller = target.TrainBrakeController;
                throttleController = target.ThrottleController;
                engineBrakeController = target.EngineBrakeController;
                brakemanBrakeController = target.BrakemanBrakeController;
                dynamicBrakeController = target.DynamicBrakeController;
            }

            void ConfirmBaseline()
            {
                if (!ReferenceEquals(locomotive, GetIdleBrakeJournalTarget(true)) || !ControllerTargetsMatch()
                    || (recoverable && (!ReferenceEquals(train.EndOfTrainDevice, initialEndOfTrain) || train.Cars.Count != initialCarCount)))
                    throw new InvalidOperationException("The train-brake target changed while the command journal baseline was being initialized.");
                if (recoverable)
                    RequireSnapshotReadyJournalCabControls(locomotive);
                periodicBrakeLocomotive = locomotive;
                periodicEndOfTrainDevice = initialEndOfTrain;
                periodicEndOfTrainCarCount = initialCarCount;
            }

            bool TargetsMatch() => ControllerTargetsMatch()
                && (!recoverable || (ReferenceEquals(periodicEndOfTrainDevice, train.EndOfTrainDevice)
                    && (periodicEndOfTrainDevice == null || (train.Cars.Count == periodicEndOfTrainCarCount && ReferenceEquals(train.Cars[^1], periodicEndOfTrainDevice)))));

            bool ControllerTargetsMatch() => ReferenceEquals(locomotive, Simulator.PlayerLocomotive)
                && ReferenceEquals(locomotive, Simulator.OriginalPlayerTrain?.LeadLocomotive)
                && ReferenceEquals(controller, locomotive.TrainBrakeController)
                && (!recoverable || ReferenceEquals(throttleController, locomotive.ThrottleController))
                && (!recoverable || ReferenceEquals(engineBrakeController, locomotive.EngineBrakeController))
                && (!recoverable || ReferenceEquals(brakemanBrakeController, locomotive.BrakemanBrakeController))
                && (!recoverable || ReferenceEquals(dynamicBrakeController, locomotive.DynamicBrakeController))
                && (!recoverable || ReferenceEquals(train, locomotive.Train))
                && controller.TrainBrakeCaptureSupported;
        }

        // Start/load at an idle simulation boundary; the caller owns the stream and serializes lifecycle calls.
        internal async Task StartBrakeJournalAsync(FileStream stream, Guid sessionId, Guid baselineId, CancellationToken cancellationToken)
        {
            MSTSLocomotive locomotive = GetIdleBrakeJournalTarget();
            double clock = Simulator.ClockTime;
            JournalFile writer = await JournalFile.CreateAsync(stream, sessionId, baselineId, clock, cancellationToken).ConfigureAwait(false);
            if (clock != Simulator.ClockTime || !ReferenceEquals(locomotive, GetIdleBrakeJournalTarget()))
                throw new InvalidOperationException("The simulation moved while the brake journal baseline was being initialized.");
            brakeJournalRecording = new BrakeJournalRecording(writer, stream.Name, locomotive, clock);
        }

        internal Task CommitBrakeJournalAsync(CancellationToken cancellationToken)
        {
            return (brakeJournalRecording ?? throw new InvalidOperationException("No brake journal is recording.")).CommitAsync(Simulator, null, cancellationToken);
        }

        // Call on the simulation thread at a checkpoint boundary; the returned task covers journal and recovery file I/O.
        internal Task CommitBrakeJournalCheckpointAsync(string recoveryPath, CancellationToken cancellationToken)
        {
            return (brakeJournalRecording ?? throw new InvalidOperationException("No brake journal is recording.")).CommitAsync(Simulator, JournalRecoverySnapshotFile.ResolvePath(recoveryPath), cancellationToken);
        }

        internal void StopBrakeJournal()
        {
            if (brakeJournalRecording?.CommitInProgress == true)
                throw new InvalidOperationException("Wait for the in-flight brake journal commit before stopping.");
            brakeJournalRecording = null;
        }

        /// <summary>Applies the analog driving request without feeding AI brake updates into live history.</summary>
        public void SetPlayerTrainBrakePercent(MSTSLocomotive locomotive, float percent)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            if (!float.IsFinite(percent))
                throw new ArgumentOutOfRangeException(nameof(percent));
            if (locomotive.TrainBrakeController?.IsValid() != true)
                return;

            if (ReplayOwnsInput)
                TakeOverReplay();
            MarkManualHistoryIncomplete();
            double clock = Simulator.ClockTime;
            bool supported = PeriodicCommandJournalAcceptingInputs && IsOriginalDrivingJournalLocomotive(locomotive)
                && locomotive.TrainBrakeController.TrainBrakeCaptureSupported;
            bool valid = double.IsFinite(clock);
            CapturePeriodicCabInput(locomotive, supported, valid,
                supported && valid ? new JournalBrakeInput(clock, JournalBrakeInputKind.SetPercent, percent, false) : null,
                nameof(SetPlayerTrainBrakePercent));
            locomotive.SetTrainBrakePercent(percent);
        }

        internal void RecordJournalBrakeInput(MSTSLocomotive locomotive, JournalBrakeInputKind kind, float? value, bool toZero)
        {
            if (executingReplay)
                return;
            brakeJournalRecording?.Record(Simulator, locomotive, kind, value, toZero);
            if (!PeriodicCommandJournalAcceptingInputs)
                return;
            ObservePeriodicJournalInputBoundary();
            if (!ReferenceEquals(locomotive, periodicBrakeLocomotive))
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, kind.ToString());
            else if (value.HasValue && !float.IsFinite(value.Value))
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.InvalidInput);
            else
                RecordPeriodicJournalInput(new JournalBrakeInput(Simulator.ClockTime, kind, value, toZero));
        }

        internal Task<bool> LoadBrakeJournalAsync(string path, Guid baselineId, CancellationToken cancellationToken) => LoadBrakeJournalCoreAsync(path, baselineId, null, cancellationToken);

        // The caller supplies a fresh, idle simulator for the matching route and must discard it if recovery fails.
        internal async Task<bool> ResumeBrakeJournalAsync(string path, string recoveryPath, CancellationToken cancellationToken)
        {
            if (Simulator.PlayerLocomotive != null || brakeJournalRecording != null || PeriodicCommandJournalActive || ReplayOwnsInput || Simulator.GamePaused || MultiPlayerManager.IsMultiPlayer() || Simulator.TimetableMode || Simulator.ActivityRun != null)
                throw new InvalidOperationException("Brake journal recovery requires a fresh, unpaused single-player explore simulator.");
            
            JournalRecoverySnapshot recovery = await JournalRecoverySnapshotFile.ReadAsync(JournalRecoverySnapshotFile.ResolvePath(recoveryPath), cancellationToken).ConfigureAwait(false);

            return !string.Equals(recovery.RouteHierarchy, Simulator.RouteModel.Hierarchy(), StringComparison.OrdinalIgnoreCase)
                ? throw new InvalidDataException("Recovery snapshot is for a different route.")
                : await LoadBrakeJournalCoreAsync(path, recovery.Checkpoint.BaselineId, recovery, cancellationToken).ConfigureAwait(false);
        }

        private async Task<bool> LoadBrakeJournalCoreAsync(string path, Guid baselineId, JournalRecoverySnapshot recovery, CancellationToken cancellationToken)
        {
            JournalCheckpoint checkpoint = recovery?.Checkpoint;
            MSTSLocomotive locomotive = recovery == null ? GetIdleBrakeJournalTarget() : null;
            ScriptedBrakeController controller = locomotive?.TrainBrakeController;
            (JournalScanResult scan, Queue<JournalBatch> batches, bool checkpointFound) = await StageBrakeJournalAsync(path, checkpoint, cancellationToken).ConfigureAwait(false);

            if (scan.Header.BaselineId != baselineId)
                throw new InvalidDataException("Brake journal does not match the baseline identity.");

            if (recovery == null)
            {
                if (scan.Header.ClockTime != Simulator.ClockTime || !ReferenceEquals(locomotive, GetIdleBrakeJournalTarget()) || !ReferenceEquals(controller, locomotive.TrainBrakeController))
                    throw new InvalidDataException("Brake journal does not match the loaded baseline.");
            }
            else
            {
                if (!checkpointFound || scan.Header.SessionId != checkpoint.SessionId)
                    throw new InvalidDataException("Brake journal checkpoint does not identify a committed batch in this session.");

                Simulator.BeforeRestore(recovery.PathName, recovery.InitialLocation);
                await Simulator.Restore(recovery.Snapshot).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                locomotive = Simulator.OriginalPlayerTrain?.LeadLocomotive;
                controller = locomotive?.TrainBrakeController;

                if (controller == null || !controller.TrainBrakeCaptureSupported || !checkpoint.MatchesBrake(controller.CaptureTrainBrakeState()))
                    throw new InvalidDataException("Brake journal checkpoint does not match the restored brake hold.");
                Simulator.PlayerLocomotive = locomotive;
            }

            if (batches.Count > 0 || checkpoint != null)
            {
                MarkReplayHistoryUnavailable();
                journalPlayback = new JournalPlaybackState(locomotive, batches);
                if (checkpoint != null)
                    controller.AdoptRestoredTrainBrakeForReplay();
            }
            return scan.IncompleteTail;
        }

        // Initialize (but do not start) a fresh Explore simulator with the persisted selections. Discard it if recovery fails.
        internal static async Task<(Simulator Simulator, bool IncompleteTail)> ResumeStartupBrakeJournalAsync(string path, string baselinePath, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            cancellationToken.ThrowIfCancellationRequested();
            JournalSegmentBaseline baseline = await JournalSegmentBaseline.ReadAsync(baselinePath, cancellationToken).ConfigureAwait(false);
            (JournalScanResult scan, Queue<JournalBatch> batches, _) = await StageBrakeJournalAsync(path, null, cancellationToken).ConfigureAwait(false);
            if (scan.Header.SessionId != baseline.SessionId || scan.Header.BaselineId != baseline.BaselineId || scan.Header.ClockTime != baseline.ClockTime)
                throw new InvalidDataException("The journal header does not match the startup baseline.");

            Simulator simulator = await RestoreJournalSegmentBaselineAsync(baseline, baseline.Snapshot, initializeSimulator, cancellationToken).ConfigureAwait(false);
            simulator.Log.journalPlayback = new JournalPlaybackState(simulator.PlayerLocomotive, batches);
            return (simulator, scan.IncompleteTail);
        }

        private static Task<Simulator> RestoreJournalSegmentBaselineAsync(JournalSegmentBaseline baseline, SimulatorSaveState snapshot,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            RestoreJournalSegmentBaselineAsync(baseline, snapshot, initializeSimulator, false, cancellationToken);

        private static async Task<Simulator> RestoreJournalSegmentBaselineAsync(JournalSegmentBaseline baseline, SimulatorSaveState snapshot,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, bool allowActivityTraffic, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Simulator simulator = await initializeSimulator(JournalSegmentBaseline.DetachSelections(baseline.ProfileSelections), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            
            bool authoredActivity = baseline.ProfileSelections.ActivityType == ActivityType.Activity;
            bool activityRunExpected = baseline.ProfileSelections.ActivityType is ActivityType.Activity or ActivityType.ExploreActivity;
            if (simulator == null || simulator.PlayerLocomotive != null || MultiPlayerManager.IsMultiPlayer() || simulator.TimetableMode || (simulator.ActivityRun != null) != activityRunExpected)
                throw new InvalidOperationException("Startup recovery requires a fresh single-player simulator in the recorded mode.");

            if (!(authoredActivity ? JournalSegmentBaseline.MatchesActivitySelections(simulator, baseline.ProfileSelections) && baseline.AuthoredActivityDigest.AsSpan().SequenceEqual(simulator.AuthoredActivityDigest.AsSpan())
                    && (allowActivityTraffic || simulator.ActivityFile.Activity.Traffic == null) && simulator.ActivityRun.Tasks.Count == 0
                    && JournalSegmentBaseline.ValidAuthoredActivitySnapshot(snapshot.Activity, simulator.ActivityRun.EventList.Count)
                    : JournalSegmentBaseline.MatchesExploreSelections(simulator, baseline.ProfileSelections))
                || !string.Equals(simulator.RouteModel.Hierarchy(), baseline.RouteHierarchy, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The initialized route, path, or authored Activity definition does not match the startup baseline.");
            if (baseline.ExternalVigilance.HasValue && baseline.ExternalVigilance.Value != simulator.Log.CameraAffectsAlerter)
                throw new InvalidDataException("The replay profile's external-vigilance setting does not match the recording.");
            if (activityRunExpected && (simulator.UserSettings.ActivityRandomizationLevel != 0 || simulator.UserSettings.WeatherRandomizationLevel != 0
                || simulator.ActivityRun.WeatherChangesPresent || simulator.ActivityRun.TempSpeedPostItems?.Count > 0))
                throw new InvalidDataException("The replay profile must disable nondeterministic Activity and weather state for journal recovery.");

            simulator.BeforeRestore(baseline.PathName, baseline.InitialLocation);
            await simulator.Restore(snapshot, baseline.GameTime, baseline.OccupationDirections,
                baseline.SignalCheckpoint).ConfigureAwait(false);
            if (baseline.ExploreWeather.HasValue)
            {
                baseline.ExploreWeather.Value.Apply(simulator);
                simulator.Log.journalWeatherBaselineRestored = true;
            }
            cancellationToken.ThrowIfCancellationRequested();
            MSTSLocomotive locomotive = simulator.OriginalPlayerTrain?.LeadLocomotive;
            ScriptedBrakeController controller = locomotive?.TrainBrakeController;

            if (controller == null || !controller.TrainBrakeCaptureSupported || controller.TrainBrakeInteractionActive)
                throw new InvalidDataException("The startup baseline does not contain an idle built-in train brake.");
            if (!MovingTablesReadyForJournalBaseline(simulator))
                throw new InvalidDataException("The startup baseline contains moving-table state that requires the viewer.");
            if (locomotive is MSTSSteamLocomotive && SteamHandleCheckpointIncomplete(locomotive))
                throw new InvalidDataException("The startup baseline does not contain settled steam handles.");
            if (baseline.GameTime.HasValue && !EndOfTrainReadyForJournalBaseline(locomotive.Train))
                throw new InvalidDataException("The startup baseline does not contain a settled, supported end-of-train layout.");
            if (baseline.ExternalVigilance == true && (!locomotive.TrainControlSystem.BuiltInVigilance || locomotive.TrainControlSystem.VigilanceRestoreRejected))
                throw new InvalidDataException("The startup baseline does not match the built-in vigilance monitor.");

            if (baseline.LeadDieselPendingFuelConsumption.HasValue)
            {
                float pending = baseline.LeadDieselPendingFuelConsumption.Value;
                if (locomotive is not MSTSDieselLocomotive diesel || !IsValidJournalPendingFuel(pending))
                    throw new InvalidDataException("The startup baseline does not match a valid pending diesel fuel debit.");
                diesel.RestorePendingFuelConsumption(pending);
            }

            JournalDieselCompanionState companionState = baseline.DieselCompanion;
            MSTSDieselLocomotive companion = companionState == null ? null : FindJournalTransferCompanion(locomotive) ?? FindJournalDistributedPowerRemote(locomotive);
            if (companionState != null)
            {
                if (companion == null || companion.CarID != companionState.CarId || !IsValidJournalPendingFuel(companionState.PendingFuelConsumption)
                    || !IsValidJournalFuelFraction(companion, companionState.FuelFraction)
                    || !baseline.LeadDieselPendingFuelConsumption.HasValue || !baseline.LeadDieselFuelFraction.HasValue
                    || !baseline.LeadDieselRelayPreviousState.HasValue || baseline.LeadDieselRelayClosingTimeRemaining.HasValue)
                    throw new InvalidDataException("The startup baseline does not match the recorded companion diesel.");
                companion.RestorePendingFuelConsumption(companionState.PendingFuelConsumption);
                companion.FuelController.SetValue(companionState.FuelFraction);
                GetJournalTransferRelay(companion).RestoreJournalTiming(companionState.PreviousRelayState, null);
            }

            if (baseline.LeadDieselRelayPreviousState.HasValue || baseline.LeadDieselRelayClosingTimeRemaining.HasValue)
            {
                ScriptedTractionCutOffRelay relay = companion == null ? GetJournalDieselRelay(locomotive) : GetJournalTransferRelay((MSTSDieselLocomotive)locomotive);
                if (relay == null || !baseline.LeadDieselRelayPreviousState.HasValue || !baseline.GameTime.HasValue)
                    throw new InvalidDataException("The startup baseline does not match the built-in diesel relay.");
                relay.RestoreJournalTiming(baseline.LeadDieselRelayPreviousState.Value, baseline.LeadDieselRelayClosingTimeRemaining);
            }

            if (baseline.LeadDieselFuelFraction.HasValue)
            {
                float fraction = baseline.LeadDieselFuelFraction.Value;
                if (locomotive is not MSTSDieselLocomotive diesel || !IsValidJournalFuelFraction(diesel, fraction))
                    throw new InvalidDataException("The startup baseline does not contain a valid normalized diesel fuel value.");
                diesel.FuelController.SetValue(fraction);
            }

            if (companion != null && FindJournalDistributedPowerRemote(locomotive) != null
                && !DistributedPowerReadyForJournalBaseline((MSTSDieselLocomotive)locomotive, companion))
                throw new InvalidDataException("The startup baseline does not contain settled distributed-power equipment.");

            if (baseline.EngineBrakeMotion != null)
            {
                ScriptedBrakeController engineBrake = locomotive.EngineBrakeController;
                if (engineBrake?.BuiltInEngineBrake != true || baseline.EngineBrakeMotion.Direction != 0)
                    throw new InvalidDataException("The startup baseline does not match an idle built-in independent brake.");
                try
                {
                    engineBrake.RestoreJournalEngineBrakeMotion(baseline.EngineBrakeMotion);
                }
                catch (ArgumentException error)
                {
                    throw new InvalidDataException("The startup baseline independent brake motion does not match the restored controller.", error);
                }
            }

            simulator.PlayerLocomotive = locomotive;
            simulator.Log.MarkReplayHistoryUnavailable();
            return simulator;
        }

        private static async Task<(JournalScanResult Scan, Queue<JournalBatch> Batches, bool CheckpointFound)> StageBrakeJournalAsync(string path, JournalCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            Queue<JournalBatch> batches = new Queue<JournalBatch>();
            int batchCount = 0;
            int inputCount = 0;
            int stepCount = 0;
            bool checkpointFound = false;
            JournalScanResult scan = await JournalFile.ScanAsync(path, batch =>
            {
                foreach (IJournalInput input in batch.Inputs)
                    if (input is not JournalBrakeInput)
                        throw new InvalidDataException("Brake-only playback does not support this journal input.");
                inputCount += batch.Inputs.Length;
                stepCount += batch.Steps.Length;
                if (++batchCount > CommandJournalRecovery.MaxLegacyBatches || inputCount > CommandJournalRecovery.MaxLegacyInputs
                    || stepCount > CommandJournalRecovery.MaxLegacySteps)
                    throw new InvalidDataException("Brake journal exceeds the supported playback window.");

                if (checkpoint == null || batch.Number > checkpoint.BatchNumber)
                    batches.Enqueue(batch);
                else if (batch.Number == checkpoint.BatchNumber)
                    checkpointFound = batch.ClockTime == checkpoint.ClockTime;
            }, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return (scan, batches, checkpointFound);
        }

        internal bool BeginNextBrakeJournalBatch()
        {
            JournalPlaybackState playback = journalPlayback ?? throw new InvalidOperationException("No brake journal is loaded.");
            if (ReplayActive || Simulator.GamePaused)
                throw new InvalidOperationException("The previous batch must be complete and simulation unpaused.");
            _ = playback.ResolveController(Simulator);
            if (!playback.Batches.TryDequeue(out JournalBatch batch))
                return false;
            ReplayEntryBuffer entries = new ReplayEntryBuffer();
            foreach (IJournalInput input in batch.Inputs)
                entries.Add(input);
            entries.Add(new JournalPlaybackBoundary(batch.ClockTime));
            BeginReplay(entries, false, 0);
            if (batch.Steps.Length != 0)
                recordedJournalPlayback = new RecordedJournalPlayback(batch.Steps, [.. batch.InputStepPositions, batch.Steps.Length], Simulator.ClockTime, null, null);
            return true;
        }

        private MSTSLocomotive GetIdleBrakeJournalTarget() => GetIdleBrakeJournalTarget(false);

        private MSTSLocomotive GetIdleBrakeJournalTarget(bool allowPaused) => GetIdleBrakeJournalTarget(allowPaused, false);

        private MSTSLocomotive GetIdleBrakeJournalTarget(bool allowPaused, bool allowPeriodicRecording)
        {
            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            ScriptedBrakeController controller = locomotive?.TrainBrakeController;
            if (brakeJournalRecording != null || (!allowPeriodicRecording && PeriodicCommandJournalActive) || ReplayOwnsInput || (!allowPaused && Simulator.GamePaused) || MultiPlayerManager.IsMultiPlayer() || !double.IsFinite(Simulator.ClockTime)
                || controller == null || !controller.TrainBrakeCaptureSupported || controller.TrainBrakeInteractionActive)
                throw new InvalidOperationException("Brake journaling requires an idle built-in player train brake.");
            return locomotive;
        }

        private sealed class JournalPlaybackBoundary : IReplayEntry
        {
            public double ClockTime { get; }

            internal JournalPlaybackBoundary(double clockTime)
            {
                ClockTime = clockTime;
            }
        }

        private sealed class JournalPlaybackState
        {
            private MSTSLocomotive locomotive;
            private ScriptedBrakeController controller;
            private MSTSNotchController throttleController;
            private ScriptedBrakeController engineBrakeController;
            private ScriptedBrakeController brakemanBrakeController;
            private MSTSNotchController dynamicBrakeController;

            internal Queue<JournalBatch> Batches { get; }

            internal JournalPlaybackState(MSTSLocomotive locomotive, Queue<JournalBatch> batches)
            {
                Rebind(locomotive);
                Batches = batches;
            }

            internal void Rebind(MSTSLocomotive locomotive)
            {
                this.locomotive = locomotive;
                controller = locomotive.TrainBrakeController;
                throttleController = locomotive.ThrottleController;
                engineBrakeController = locomotive.EngineBrakeController;
                brakemanBrakeController = locomotive.BrakemanBrakeController;
                dynamicBrakeController = locomotive.DynamicBrakeController;
            }

            internal MSTSLocomotive ResolveController(Simulator simulator)
            {
                return MultiPlayerManager.IsMultiPlayer() || !ReferenceEquals(locomotive, simulator.PlayerLocomotive) || !ReferenceEquals(controller, locomotive.TrainBrakeController)
                    || !controller.TrainBrakeCaptureSupported
                    ? throw new InvalidDataException("The brake journal playback target changed.")
                    : locomotive;
            }

            internal MSTSLocomotive ResolveBrakemanBrakeTarget(Simulator simulator)
            {
                _ = ResolveController(simulator);
                return !ReferenceEquals(brakemanBrakeController, locomotive.BrakemanBrakeController)
                    ? throw new InvalidDataException("The brakeman brake journal playback target changed.")
                    : locomotive;
            }

            internal MSTSLocomotive ResolveDynamicBrakeTarget(Simulator simulator)
            {
                _ = ResolveController(simulator);
                return !ReferenceEquals(dynamicBrakeController, locomotive.DynamicBrakeController)
                    ? throw new InvalidDataException("The dynamic brake journal playback target changed.")
                    : locomotive;
            }

            internal MSTSLocomotive ResolveEngineBrakeTarget(Simulator simulator)
            {
                _ = ResolveController(simulator);
                return !ReferenceEquals(engineBrakeController, locomotive.EngineBrakeController)
                    ? throw new InvalidDataException("The independent brake journal playback target changed.")
                    : locomotive;
            }

            internal MSTSLocomotive ResolveThrottleTarget(Simulator simulator)
            {
                _ = ResolveController(simulator);
                return !ReferenceEquals(locomotive, simulator.OriginalPlayerTrain?.LeadLocomotive)
                    || !ReferenceEquals(throttleController, locomotive.ThrottleController)
                    || !locomotive.StandaloneJournalThrottleAvailable
                    ? throw new InvalidDataException("The journal playback target is not the original standalone throttle.")
                    : locomotive;
            }
        }

        private sealed class BrakeJournalRecording
        {
            private readonly JournalFile writer;
            private readonly string journalPath;
            private readonly MSTSLocomotive locomotive;
            private readonly ScriptedBrakeController controller;
            private List<JournalBrakeInput> inputs = new List<JournalBrakeInput>();
            private double lastObservedClock;
            private double frozenClock;
            private List<JournalBrakeInput> frozenInputs;
            private string frozenRecoveryPath;
            private byte[] frozenRecovery;
            private Task journalWrite;
            private Task commit;
            private string invalidReason;

            internal bool CommitInProgress => commit != null && !commit.IsCompleted;

            internal BrakeJournalRecording(JournalFile writer, string journalPath, MSTSLocomotive locomotive, double clock)
            {
                this.writer = writer;
                this.journalPath = journalPath;
                this.locomotive = locomotive;
                controller = locomotive.TrainBrakeController;
                lastObservedClock = clock;
            }

            internal void ObserveBoundary(Simulator simulator)
            {
                if (invalidReason != null)
                    return;
                if (MultiPlayerManager.IsMultiPlayer() || simulator.GamePaused)
                    Invalidate("Multiplayer and native pauses are outside this brake journal slice.");
                if (!ReferenceEquals(locomotive, simulator.PlayerLocomotive) || !ReferenceEquals(controller, locomotive.TrainBrakeController)
                    || !controller.TrainBrakeCaptureSupported)
                    Invalidate("The player brake target changed.");
                if (!double.IsFinite(simulator.ClockTime) || simulator.ClockTime < lastObservedClock)
                    Invalidate("The simulation clock moved backward or became invalid.");
                lastObservedClock = simulator.ClockTime;
            }

            internal void Record(Simulator simulator, MSTSLocomotive source, JournalBrakeInputKind kind, float? value, bool toZero)
            {
                ObserveBoundary(simulator);
                if (invalidReason != null || !ReferenceEquals(source, locomotive))
                    return;
                if (inputs.Count == JournalFile.MaxInputsPerBatch || (value.HasValue && !float.IsFinite(value.Value)))
                {
                    Invalidate("The pending brake journal batch overflowed or contained an invalid value.");
                    return;
                }
                inputs.Add(new JournalBrakeInput(lastObservedClock, kind, value, toZero));
            }

            internal Task CommitAsync(Simulator simulator, string recoveryPath, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (CommitInProgress)
                    throw new InvalidOperationException("A brake journal commit is already in progress.");
                if (commit != null && !commit.IsCompletedSuccessfully)
                {
                    // Retry the same boundary, including when cancellation preceded the writer freezing the frame.
                    if (!string.Equals(recoveryPath, frozenRecoveryPath, StringComparison.Ordinal))
                        throw new InvalidOperationException("Retry the pending journal boundary using the original commit operation.");
                }
                else
                {
                    ObserveBoundary(simulator);
                    if (invalidReason != null)
                        throw new InvalidOperationException(invalidReason);
                    frozenRecovery = recoveryPath == null ? null : FreezeRecovery(simulator, recoveryPath);
                    frozenRecoveryPath = recoveryPath;
                    frozenClock = lastObservedClock;
                    frozenInputs = inputs;
                    inputs = new List<JournalBrakeInput>();
                    journalWrite = null;
                }
                if (journalWrite?.IsCompletedSuccessfully != true)
                    journalWrite = writer.HasPendingBatch ? writer.RetryPendingAsync(cancellationToken) : writer.AppendAsync(frozenClock, frozenInputs, cancellationToken);
                commit = frozenRecovery == null ? journalWrite : PublishRecoveryAsync(cancellationToken);
                return commit;
            }

            private byte[] FreezeRecovery(Simulator simulator, string recoveryPath)
            {
                if (string.Equals(journalPath, recoveryPath, StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Journal and recovery files must have distinct paths.", nameof(recoveryPath));
                if (simulator.TimetableMode || simulator.ActivityRun != null || simulator.OriginalPlayerTrain?.LeadLocomotive != locomotive)
                    throw new InvalidOperationException("Brake journal recovery requires the original lead locomotive in explore mode.");
                TrainBrakeCaptureState capture = controller.CaptureTrainBrakeState();
                if (capture?.Started == null || capture.Current.Motion.Direction == 0)
                    throw new InvalidOperationException("An active journal checkpoint requires a moving built-in train brake hold.");
                JournalCheckpoint checkpoint = new JournalCheckpoint(writer.Header.SessionId, writer.Header.BaselineId,
                    writer.NextBatchNumber, lastObservedClock, capture);
                // Native snapshot collection may complete asynchronously. Do not return control to the simulation until it is serialized.
                SimulatorSaveState snapshot = simulator.Snapshot().AsTask().GetAwaiter().GetResult();
                return JournalRecoverySnapshotFile.Freeze(new JournalRecoverySnapshot(checkpoint, simulator.RouteModel.Hierarchy(), simulator.PathName, simulator.InitialLocation, snapshot));
            }

            private async Task PublishRecoveryAsync(CancellationToken cancellationToken)
            {
                await journalWrite.ConfigureAwait(false);
                await JournalRecoverySnapshotFile.PublishAsync(frozenRecoveryPath, frozenRecovery, cancellationToken).ConfigureAwait(false);
                frozenRecovery = null;
            }

            internal void Invalidate(string reason)
            {
                if (invalidReason != null)
                    return;
                invalidReason = reason;
                inputs.Clear();
                Trace.TraceWarning($"Brake journal recording stopped: {reason}");
            }
        }
    }
}