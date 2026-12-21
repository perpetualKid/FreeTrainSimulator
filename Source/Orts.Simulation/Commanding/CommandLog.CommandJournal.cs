using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Signalling;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private PeriodicCommandJournal periodicCommandJournal;
        private CommandJournalRecording commandJournalRecording;
        private ProfileSelectionsModel commandJournalSelections;
        private Func<bool> commandJournalTargetsMatch;
        private Action<MSTSLocomotive> rebindCommandJournalController;
        private double periodicCommandClock;
        private double? periodicJournalTime;
        private double PeriodicCommitClock => periodicJournalTime ?? periodicCommandClock;
        private double? periodicNativeClock;

        private CommandJournalStopReason? CommandJournalFailure => periodicCommandJournal?.Failure;

        private bool PeriodicCommandJournalActive => periodicCommandJournal != null && !periodicCommandJournal.Stopped;
        private bool PeriodicCommandJournalAcceptingInputs => PeriodicCommandJournalActive && !CommandJournalFailure.HasValue;

        /// <summary>Whether new replay history for this run can come only from the command journal.</summary>
        public bool JournalOnlyReplay { get; private set; }
        public bool ShortJournalRollover { get; set; }

        /// <summary>First omitted command encountered in the replayed range, in simulation seconds.</summary>
        public double? JournalCommandLimitationClock { get; private set; }

        /// <summary>Continues legacy capture after a standalone Explore Resume only if the loaded prefix can be extended.</summary>
        public void NoteStandaloneExploreResume(double originClock)
        {
            NoteSnapshotResume();
            if (ReplayHistory.Count == 0 || manualHistoryState != ManualHistoryState.Available
                || (CameraAffectsAlerter && (cameraHistoryOmitted || !HasInitialReplayCabOccupancy(originClock))))
                UseJournalOnlyReplay();
        }

        private void UseJournalOnlyReplay()
        {
            JournalOnlyReplay = true;
            DiscardManualReplayHistory();
        }

        /// <summary>Starts command journal recording while the simulation is idle.</summary>
        /// <remarks>Serialize recording lifecycle calls and await startup before handing the simulator to the updater.</remarks>
        public Task<CommandJournalRecording> StartCommandJournalRecordingAsync(string journalPath, Guid sessionId, Guid baselineId, CancellationToken cancellationToken) =>
            StartCommandJournalRecordingCoreAsync(journalPath, null, sessionId, baselineId, null, null, RetainedJournalUsage.Empty, false, cancellationToken);

        /// <summary>Publishes a native Explore startup baseline and starts recording from that boundary.</summary>
        /// <remarks>Call after starting the simulator, and await completion before any live input or updates. Serialize lifecycle calls.</remarks>
        public Task<CommandJournalRecording> StartRecoverableCommandJournalRecordingAsync(string journalPath, string baselinePath, Guid sessionId, Guid baselineId, ProfileSelectionsModel profileSelections, CancellationToken cancellationToken)
            => StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, sessionId, baselineId, profileSelections, false, cancellationToken);

        /// <summary>Starts a recoverable recording and optionally disables manual replay capture after successful startup.</summary>
        public async Task<CommandJournalRecording> StartRecoverableCommandJournalRecordingAsync(string journalPath, string baselinePath, Guid sessionId,
            Guid baselineId, ProfileSelectionsModel profileSelections, bool journalOnlyReplay, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (journalOnlyReplay && profileSelections?.ActivityType == ActivityType.Activity)
                throw new InvalidOperationException("The authored Activity pilot retains manual replay capture.");
            (string fullJournalPath, string fullBaselinePath) = ResolveCommandJournalPair(journalPath, baselinePath);
            CommandJournalRecording recording = await StartCommandJournalRecordingCoreAsync(fullJournalPath, fullBaselinePath, sessionId, baselineId,
                JournalSegmentBaseline.DetachSelections(profileSelections), null, RetainedJournalUsage.Empty, false, cancellationToken).ConfigureAwait(false);
            if (journalOnlyReplay)
                UseJournalOnlyReplay();
            return recording;
        }

        private void CaptureLiveCabSwitch(MSTSLocomotive target, CabSwitchAction action, string command)
        {
            if (executingReplay)
                return;
            brakeJournalRecording?.Invalidate("An unsupported command was applied.");
            if (ReplayOwnsInput)
                TakeOverReplay();
            bool valid = double.IsFinite(Simulator.ClockTime);
            bool supported = IsOriginalDrivingJournalLocomotive(target);
            string fingerprint = null;
            if (supported && valid && PeriodicCommandJournalAcceptingInputs && RequiresCabSwitchConsist(action))
            {
                fingerprint = CabSwitchConsistFingerprint(target);
                supported = fingerprint != null;
            }
            CapturePeriodicCabInput(target, supported, valid,
                supported && valid && PeriodicCommandJournalAcceptingInputs ? new CabSwitchInput(Simulator.ClockTime)
                {
                    Action = action,
                    ConsistFingerprint = fingerprint,
                } : null, command);
        }

        private bool RequiresCabSwitchConsist(CabSwitchAction action) => Simulator.ActivityType == ActivityType.Activity
            && action is CabSwitchAction.OpenLeftDoors or CabSwitchAction.CloseLeftDoors or CabSwitchAction.OpenRightDoors or CabSwitchAction.CloseRightDoors
                or CabSwitchAction.ApplyHandbrakes or CabSwitchAction.ReleaseHandbrakes or CabSwitchAction.AdvanceRetainers or CabSwitchAction.ResetRetainers
                or CabSwitchAction.ConnectHoses or CabSwitchAction.DisconnectHoses or CabSwitchAction.InitializeBrakes;

        private string CabSwitchConsistFingerprint(MSTSLocomotive target) =>
            target.Train.GetConsistFingerprint(GetReplayStockPath, requireCarOwnership: true, static (_, _) => { });

        private void ApplyJournalCabSwitch(CabSwitchInput input)
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            CabSwitchAction action = input.Action;
            if (RequiresCabSwitchConsist(action) && (input.ConsistFingerprint == null
                || !string.Equals(input.ConsistFingerprint, CabSwitchConsistFingerprint(target), StringComparison.Ordinal)))
                throw new InvalidDataException("Journal train-wide cab switch does not match the recorded consist.");
            switch (action)
            {
                case CabSwitchAction.WipersOff:
                case CabSwitchAction.WipersOn:
                    target.ApplyWiperState(action == CabSwitchAction.WipersOn);
                    break;
                case CabSwitchAction.HeadlightIncrease:
                    ApplyHeadlightRequest(target, HeadlightAction.Increase);
                    break;
                case CabSwitchAction.HeadlightDecrease:
                    ApplyHeadlightRequest(target, HeadlightAction.Decrease);
                    break;
                case CabSwitchAction.HeadlightRailDriverSwitch:
                    ApplyHeadlightRequest(target, HeadlightAction.RailDriverSwitch);
                    break;
                case CabSwitchAction.SanderOff:
                case CabSwitchAction.SanderOn:
                    ApplySander(target, action == CabSwitchAction.SanderOn);
                    break;
                case CabSwitchAction.CabLightOff:
                case CabSwitchAction.CabLightOn:
                    if (target is MSTSSteamLocomotive)
                        throw new InvalidDataException("Journal cab-light input requires a non-steam locomotive.");
                    target.SetCabLightState(action == CabSwitchAction.CabLightOn);
                    break;
                case CabSwitchAction.BellOff:
                case CabSwitchAction.BellOn:
                    target.ManualBell = action == CabSwitchAction.BellOn;
                    break;
                case CabSwitchAction.VacuumExhausterOff:
                case CabSwitchAction.VacuumExhausterOn:
                    ApplyVacuumExhauster(target, action == CabSwitchAction.VacuumExhausterOn);
                    break;
                case CabSwitchAction.OpenLeftDoors:
                case CabSwitchAction.CloseLeftDoors:
                    target.Train.SetDoors(DoorSide.Left, action == CabSwitchAction.OpenLeftDoors, broadcast: false);
                    break;
                case CabSwitchAction.OpenRightDoors:
                case CabSwitchAction.CloseRightDoors:
                    target.Train.SetDoors(DoorSide.Right, action == CabSwitchAction.OpenRightDoors, broadcast: false);
                    break;
                case CabSwitchAction.ApplyHandbrakes:
                case CabSwitchAction.ReleaseHandbrakes:
                    ApplyTrainBrakeEquipment(target, action == CabSwitchAction.ApplyHandbrakes
                        ? TrainBrakeEquipmentAction.ApplyHandbrakes : TrainBrakeEquipmentAction.ReleaseHandbrakes);
                    break;
                case CabSwitchAction.AdvanceRetainers:
                case CabSwitchAction.ResetRetainers:
                    ApplyTrainBrakeEquipment(target, action == CabSwitchAction.AdvanceRetainers
                        ? TrainBrakeEquipmentAction.AdvanceRetainers : TrainBrakeEquipmentAction.ResetRetainers);
                    break;
                case CabSwitchAction.ConnectHoses:
                case CabSwitchAction.DisconnectHoses:
                    ApplyTrainBrakeEquipment(target, action == CabSwitchAction.ConnectHoses
                        ? TrainBrakeEquipmentAction.ConnectHoses : TrainBrakeEquipmentAction.DisconnectHoses);
                    break;
                case CabSwitchAction.InitializeBrakes:
                    target.Train.UnconditionalInitializeBrakes();
                    break;
                case CabSwitchAction.EmergencyPushButtonReleased:
                case CabSwitchAction.EmergencyPushButtonPressed:
                    ApplyEmergencyPushButton(target, action == CabSwitchAction.EmergencyPushButtonPressed);
                    break;
                case CabSwitchAction.GenericItem1Off:
                case CabSwitchAction.GenericItem1On:
                    target.SetGenericCabItemState(GenericCabItem.Item1, action == CabSwitchAction.GenericItem1On);
                    break;
                case CabSwitchAction.GenericItem2Off:
                case CabSwitchAction.GenericItem2On:
                    target.SetGenericCabItemState(GenericCabItem.Item2, action == CabSwitchAction.GenericItem2On);
                    break;
                case CabSwitchAction.OdometerCountDown:
                case CabSwitchAction.OdometerCountUp:
                    target.SetOdometerDirection(action == CabSwitchAction.OdometerCountUp);
                    break;
                case CabSwitchAction.OdometerResetReleased:
                case CabSwitchAction.OdometerResetPressed:
                    ApplyReplayOdometerReset(target, action == CabSwitchAction.OdometerResetPressed);
                    break;
                case CabSwitchAction.MasterKeyOff:
                case CabSwitchAction.MasterKeyOn:
                    ApplyMasterKeyRequest(ResolveMasterKeyTarget(), action == CabSwitchAction.MasterKeyOn);
                    break;
                case CabSwitchAction.WaterScoopRaised:
                case CabSwitchAction.WaterScoopLowered:
                    target.SetWaterScoop(action == CabSwitchAction.WaterScoopLowered, Simulator.Confirmer);
                    break;
                default:
                    throw new InvalidDataException("Unknown journal cab switch action.");
            }
        }

        /// <summary>Drains a recoverable Explore recording and starts a new segment at the same simulation boundary.</summary>
        /// <remarks>
        /// Hold exclusive simulation access (including input and other journal lifecycle calls) until this task completes.
        /// Requires an idle built-in train brake and independent brake (if fitted and built-in),
        /// a snapshot-ready standalone throttle (if fitted), no active out-of-control incident, and two new paths.
        /// Once the drain starts it cannot be canceled.
        /// On failure or cancellation, inspect <see cref="CommandJournalRecording.RecordingActive"/> on the old handle:
        /// a closed recording is not restarted. The predecessor files are not removed or replaced.
        /// </remarks>
        public async Task<CommandJournalRecording> HandoffCommandJournalRecordingAsync(CommandJournalRecording current, string journalPath,
            string baselinePath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(current);
            if (!ReferenceEquals(current, commandJournalRecording) || !current.RecordingActive || commandJournalSelections == null
                || !JournalSegmentBaseline.IsExploreMode(commandJournalSelections.ActivityType))
                throw new InvalidOperationException("Only the active recoverable Explore recording can be handed off.");
            PeriodicCommandJournal previous = periodicCommandJournal;

            if (!previous.CanAddRetainedPair)
                throw new InvalidOperationException("The retained command journal segment limit has been reached.");

            (string fullJournalPath, string fullBaselinePath) = ResolveCommandJournalPair(journalPath, baselinePath);
            MSTSLocomotive locomotive = GetIdleBrakeJournalTarget(true, true);
            RequireSnapshotReadyJournalCabControls(locomotive);
            RequireAdhesionJournalCutReady();
            if (cruiseCabThrottleBaselineReady && locomotive.CruiseCabThrottleEquipmentAvailable && !locomotive.CruiseCabThrottleReadyForBaseline)
                throw new InvalidOperationException("A journal handoff requires a settled cruise-equipped cab throttle.");
            if (journalDistributedPowerAvailable)
                GetDistributedPowerBaselineRemote(locomotive, true);
            double clock = Simulator.ClockTime;
            CommandJournalDrainResult drain = await current.StopAsync().ConfigureAwait(false);

            if (!drain.CompletedCleanly)
                throw new IOException($"The previous journal did not drain cleanly; unacknowledged inputs: {drain.UnacknowledgedInputCount}.");

            cancellationToken.ThrowIfCancellationRequested();
            (JournalPredecessor predecessor, RetainedJournalUsage usage) = previous.GetDrainedBoundary(PeriodicCommitClock);

            return Simulator.ClockTime != clock
                ? throw new InvalidOperationException("The simulation moved while the previous journal was being drained.")
                : await StartCommandJournalRecordingCoreAsync(fullJournalPath, fullBaselinePath, previous.SessionId, Guid.NewGuid(),
                commandJournalSelections, predecessor, usage, false, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Ends recovery playback and starts an independent recording at the recovered boundary.</summary>
        /// <remarks>
        /// Invoke only after the caller has accepted live takeover. Hold exclusive simulation access until completion;
        /// apply the triggering live input afterwards, once. If publication fails after takeover, live play may continue
        /// without recording. The original recovery artifacts are never modified.
        /// </remarks>
        public Task<CommandJournalRecording> BranchRecoveredCommandJournalAsync(string journalPath, string baselinePath, Guid sessionId, CancellationToken cancellationToken) =>
            BranchRecoveredCommandJournalAsync(journalPath, baselinePath, sessionId, null, cancellationToken);

        /// <summary>Starts a recovery branch with the live viewer's cab occupancy when available.</summary>
        public async Task<CommandJournalRecording> BranchRecoveredCommandJournalAsync(string journalPath, string baselinePath, Guid sessionId, bool? insideCab, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!CanBranchRecoveredCommandJournal)
                throw new InvalidOperationException("Branch recording requires a supported journal playback endpoint.");

            RequireAdhesionJournalCutReady();
            RequireCabMultiPositionCutReady(Simulator.PlayerLocomotive);
            (string fullJournalPath, string fullBaselinePath) = ResolveCommandJournalPair(journalPath, baselinePath);
            ProfileSelectionsModel selections = recoveryBranchSelections;
            TakeOverReplay();
            if (insideCab.HasValue)
                SetLiveCabOccupancy(insideCab.Value);
            CommandJournalRecording recording = await StartCommandJournalRecordingCoreAsync(fullJournalPath, fullBaselinePath, sessionId, Guid.NewGuid(),
                selections, null, RetainedJournalUsage.Empty, true, cancellationToken).ConfigureAwait(false);
            // Journal playback has no legacy origin history to continue.
            UseJournalOnlyReplay();
            return recording;
        }

        private static (string JournalPath, string BaselinePath) ResolveCommandJournalPair(string journalPath, string baselinePath)
        {
            string fullJournalPath = Path.GetFullPath(journalPath);
            string fullBaselinePath = JournalSegmentBaseline.ResolvePath(baselinePath);
            return string.Equals(fullJournalPath, fullBaselinePath, StringComparison.OrdinalIgnoreCase)
                ? throw new ArgumentException("The journal and baseline must use different files.", nameof(baselinePath))
                : ((string JournalPath, string BaselinePath))(fullJournalPath, fullBaselinePath);
        }

        private async Task<CommandJournalRecording> StartCommandJournalRecordingCoreAsync(string journalPath, string baselinePath, Guid sessionId, Guid baselineId, 
            ProfileSelectionsModel profileSelections, JournalPredecessor predecessor, RetainedJournalUsage priorUsage, bool recoveredBranch, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool authoredActivity = profileSelections?.ActivityType == ActivityType.Activity;
            bool activityRunExpected = profileSelections?.ActivityType is ActivityType.Activity or ActivityType.ExploreActivity;
            (Action confirmBaseline, Func<bool> targetsMatch, Action<MSTSLocomotive> rebind) = PrepareCommandJournalCapture(baselinePath != null, activityRunExpected);
            double clock = Simulator.ClockTime;
            double gameTime = Simulator.GameTime;
            double? journalTime = baselinePath != null && profileSelections != null && JournalSegmentBaseline.IsExploreMode(profileSelections.ActivityType)
                ? (predecessor == null ? clock : periodicJournalTime) : null;
            bool externalVigilance = CameraAffectsAlerter;
            ExploreWeatherState? exploreWeather = ExploreWeatherSupported ? ExploreWeatherState.Capture(Simulator) : null;
            JournalSegmentBaseline baseline = null;
            MSTSDieselLocomotive distributedPowerRemote = null;
            if (baselinePath != null)
            {
                (baseline, distributedPowerRemote) = await CaptureJournalBaselineAsync(sessionId, baselineId, profileSelections, predecessor != null, false, recoveredBranch).ConfigureAwait(false);
                ConfirmStartupBoundary();
            }

            FileStream stream = null;
            bool baselinePublished = false;
            try
            {
                stream = new FileStream(journalPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous);
                if (baseline != null)
                {
                    ProfileSelectionsModel displaySelections = authoredActivity ? baseline.ProfileSelections with
                    {
                        StartTime = Simulator.ActivityModel.StartTime,
                        Season = Simulator.Season,
                        Weather = Simulator.WeatherType,
                    } : baseline.ProfileSelections;
                    byte[] header = predecessor == null
                        ? RecoveryBaselineHeaderCodec.Encode(sessionId, displaySelections, Simulator.UserSettings.Name, Simulator.RouteModel.Name,
                            authoredActivity ? Simulator.ActivityModel.Name : Simulator.PlayerPath?.Name,
                            authoredActivity ? Simulator.ActivityModel.ConsistId : Simulator.ExploreConsistName,
                            authoredActivity && Simulator.ActivityFile.Activity.Traffic != null, baseline.DrivingSession)
                        : RecoveryBaselineHeaderCodec.EncodeWithoutSummary();
                    await baseline.PublishAsync(baselinePath, header, cancellationToken).ConfigureAwait(false);
                    baselinePublished = true;
                    ConfirmStartupBoundary();
                }
                PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, baselineId, clock, predecessor, priorUsage,
                    baseline != null, Simulator.ShortJournalRollover, TimeProvider.System, journalTime, cancellationToken).ConfigureAwait(false);
                if (baseline != null && !baseline.CapturesSlipperyTrackDraws && !authoredActivity && predecessor == null && Simulator.InterimCheckpointIntervalSeconds > 0)
                {
                    try
                    {
                        journal.EnableInterimCheckpoints(await JournalInterimCheckpoint.HashBaselineAsync(baselinePath, cancellationToken).ConfigureAwait(false));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not enable interim journal checkpoints: {error.Message}");
                    }
                }
                ConfirmStartupBoundary();
                CommandJournalRecording recording = new CommandJournalRecording(journal, () => StopCommandJournalRecordingAsync(journal));
                commandJournalTargetsMatch = baseline == null ? targetsMatch : () => targetsMatch() && CameraAffectsAlerter == externalVigilance;
                rebindCommandJournalController = baseline == null ? null : rebind;
                SetJournalDieselCapabilities(baseline, Simulator.PlayerLocomotive);
                cruiseCabThrottleBaselineReady = baseline != null && Simulator.PlayerLocomotive.CruiseCabThrottleEquipmentAvailable && Simulator.PlayerLocomotive.CruiseCabThrottleReadyForBaseline;
                periodicCommandClock = clock;
                periodicJournalTime = journalTime;
                recordsSlipperyTrackDraws = baseline?.CapturesSlipperyTrackDraws == true;
                periodicCommandJournal = journal;
                commandJournalRecording = recording;
                commandJournalSelections = profileSelections;
                nextInterimCheckpoint = gameTime + Simulator.InterimCheckpointIntervalSeconds;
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
                if (clock != Simulator.ClockTime || gameTime != Simulator.GameTime || CameraAffectsAlerter != externalVigilance)
                    throw new InvalidOperationException("The simulation moved while the command journal baseline was being initialized.");
                if (exploreWeather.HasValue && exploreWeather.Value != ExploreWeatherState.Capture(Simulator))
                    throw new InvalidOperationException("The weather changed while the command journal baseline was being initialized.");
                confirmBaseline();
                if (distributedPowerRemote != null && !ReferenceEquals(distributedPowerRemote, GetDistributedPowerBaselineRemote(Simulator.PlayerLocomotive, true)))
                    throw new InvalidOperationException("The distributed-power target changed while the journal baseline was being initialized.");
            }
        }

        private async ValueTask<(JournalSegmentBaseline Baseline, MSTSDieselLocomotive Remote)> CaptureJournalBaselineAsync(
            Guid sessionId, Guid baselineId, ProfileSelectionsModel profileSelections, bool successor, bool interim, bool recoveredBranch)
        {
            double clock = Simulator.ClockTime;
            double gameTime = Simulator.GameTime;
            bool externalVigilance = CameraAffectsAlerter;
                if (Simulator.PlayerLocomotive.Train.IndependentDistributedPowerBrake)
                    throw new InvalidOperationException("A recovery baseline cannot start during independent distributed-power braking.");
                if (externalVigilance && !Simulator.PlayerLocomotive.TrainControlSystem.BuiltInVigilance)
                    throw new InvalidOperationException("External vigilance recording requires the built-in monitor.");
                bool authoredActivity = profileSelections.ActivityType == ActivityType.Activity;
                bool activityRunExpected = profileSelections.ActivityType is ActivityType.Activity or ActivityType.ExploreActivity;
                bool launchStateMatches = authoredActivity
                    ? JournalSegmentBaseline.MatchesActivitySelections(Simulator, profileSelections)
                        && !Simulator.AuthoredActivityDigest.IsDefaultOrEmpty && Simulator.ActivityRun.AuthoredJournalStateRestorable
                        && (recoveredBranch || Simulator.GameTime == 0 && !Simulator.ActivityRun.PendingEvent)
                        && Simulator.ActivityRun.Tasks.Count == 0 && (!recoveredBranch || Simulator.ActivityFile.Activity.Traffic == null)
                    : JournalSegmentBaseline.MatchesExploreSelections(Simulator, profileSelections);
                if (!launchStateMatches || activityRunExpected && (Simulator.UserSettings.ActivityRandomizationLevel != 0
                    || Simulator.UserSettings.WeatherRandomizationLevel != 0 || Simulator.ActivityRun.WeatherChangesPresent
                    || Simulator.ActivityRun.TempSpeedPostItems?.Count > 0))
                    throw new InvalidOperationException("Launch state is outside the supported startup journal scope.");
                RequireRestorableCruiseAndCombinedDynamicBrake(Simulator.PlayerLocomotive);
                RequireCabMultiPositionCutReady(Simulator.PlayerLocomotive);
                ScriptedBrakeController engineBrake = Simulator.PlayerLocomotive.EngineBrakeController;
                TrainBrakeMotionState engineBrakeMotion = engineBrake?.BuiltInEngineBrake == true ? engineBrake.CaptureJournalEngineBrakeMotion() : null;
                MSTSDieselLocomotive diesel = Simulator.PlayerLocomotive as MSTSDieselLocomotive;
                // Replay from an earlier segment must admit every command recorded in its successors.
                MSTSDieselLocomotive transferCompanion = !successor || journalLeadTransferAvailable ? FindJournalTransferCompanion(diesel) : null;
                MSTSDieselLocomotive distributedPowerRemote = !successor || journalDistributedPowerAvailable ? GetDistributedPowerBaselineRemote(diesel, successor) : null;
                SimulatorSaveState snapshot = interim ? await Simulator.CaptureSnapshotAsync().ConfigureAwait(false) : await Simulator.Snapshot().ConfigureAwait(false);
                ExploreWeatherState? exploreWeather = ExploreWeatherSupported ? ExploreWeatherState.Capture(Simulator) : null;
                if (exploreWeather.HasValue && !exploreWeather.Value.Valid())
                    throw new InvalidOperationException("A journal baseline requires valid Explore weather.");
                MSTSDieselLocomotive companion = transferCompanion ?? distributedPowerRemote;
                ScriptedTractionCutOffRelay relay = companion == null ? GetJournalDieselRelay(diesel) : GetJournalTransferRelay(diesel);
                (TractionCutOffRelayState? previousState, double? closingTimeRemaining) = relay?.CaptureJournalTiming() ?? default;
                JournalSegmentBaseline baseline = new JournalSegmentBaseline(sessionId, baselineId, clock, Simulator.RouteModel.Hierarchy(), profileSelections, snapshot, gameTime)
                {
                    AuthoredActivityDigest = authoredActivity ? Simulator.AuthoredActivityDigest : default,
                    ExploreWeather = exploreWeather,
                    CapturesSlipperyTrackDraws = interim || successor ? recordsSlipperyTrackDraws : SupportsSlipperyTrackDraws(diesel),
                    DrivingSession = Simulator.DrivingSession,
                    PathName = Simulator.PathName,
                    InitialLocation = Simulator.InitialLocation,
                    EngineBrakeMotion = engineBrakeMotion,
                    ExternalVigilance = externalVigilance,
                    OccupationDirections = SignalEnvironment.CaptureJournalOccupationDirections(snapshot.SignalEnvironmentSaveState),
                    SignalCheckpoint = Simulator.SignalEnvironment.CaptureJournalSignalCheckpoint(),
                    LeadDieselPendingFuelConsumption = diesel?.PendingFuelConsumption,
                    LeadDieselRelayPreviousState = previousState,
                    LeadDieselRelayClosingTimeRemaining = closingTimeRemaining,
                    LeadDieselFuelFraction = companion != null || SupportsJournalDieselRefill(diesel) ? diesel.FuelController.CurrentValue : null,
                    DieselCompanion = companion == null ? null : new JournalDieselCompanionState
                    {
                        CarId = companion.CarID,
                        PendingFuelConsumption = companion.PendingFuelConsumption,
                        FuelFraction = companion.FuelController.CurrentValue,
                        PreviousRelayState = GetJournalTransferRelay(companion).CaptureJournalTiming().PreviousState.Value,
                    },
                };
                return (baseline, distributedPowerRemote);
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
            return journal.StopAsync(PeriodicCommitClock);
        }

        private void ObservePeriodicCommandBoundary(double expectedClock)
        {
            if (!PeriodicCommandJournalAcceptingInputs)
                return;
            bool activityRunExpected = commandJournalSelections?.ActivityType is ActivityType.Activity or ActivityType.ExploreActivity;
            if (MultiPlayerManager.IsMultiPlayer() || Simulator.TimetableMode
                || (Simulator.ActivityRun != null) != activityRunExpected)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
            else if (!commandJournalTargetsMatch())
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.TargetChanged);
            else if (LiveMovingTableStateUnsupported)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
            else if (!double.IsFinite(Simulator.ClockTime) || Simulator.ClockTime != expectedClock)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.ClockDiscontinuity);
        }

        internal void InvalidatePeriodicCommandJournal(CommandJournalStopReason reason) => InvalidatePeriodicCommandJournal(reason, null);

        internal void InvalidatePeriodicCommandJournal(CommandJournalStopReason reason, string command)
        {
            if (reason == CommandJournalStopReason.UnsupportedCommand)
            {
                // During a native step the next recorded position is still its starting boundary.
                periodicCommandJournal?.NoteSkippedCommand(periodicCommandClock, command);
                return;
            }
            periodicCommandJournal?.Invalidate(reason, command);
        }

        private void ObservePeriodicJournalInputBoundary() => ObservePeriodicCommandBoundary(periodicNativeClock ?? periodicCommandClock);

        private void RecordPeriodicJournalInput(IJournalInput input)
        {
            if (periodicNativeClock.HasValue)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState, input.GetType().Name);
            else
                periodicCommandJournal.Record(input);
        }

        public bool CaptureJournalSaveMarker(Guid checkpointId)
        {
            return CanCaptureJournalSaveMarker()
                && periodicCommandJournal.TryRecordSaveMarker(new JournalSaveMarker(Simulator.ClockTime, checkpointId));
        }

        /// <summary>Captures a marker at the current simulation boundary and acknowledges it only after the journal batch is durable.</summary>
        public Task<bool> CaptureDurableJournalSaveMarkerAsync(Guid checkpointId)
        {
            if (!CanCaptureJournalSaveMarker())
                return Task.FromResult(false);

            Task<bool> durability = periodicCommandJournal.RecordSaveMarkerUntilDurable(new JournalSaveMarker(Simulator.ClockTime, checkpointId));
            if (periodicCommandJournal.InterimEnabled && Simulator.InterimCheckpointIntervalSeconds > 0 && !durability.IsCompleted)
                periodicCommandJournal.CommitAtBoundaryWithInterim(PeriodicCommitClock, CaptureInterimCheckpoint, true);
            return durability;
        }

        private bool CanCaptureJournalSaveMarker()
        {
            if (!PeriodicCommandJournalAcceptingInputs || commandJournalSelections == null
                || ReplayOwnsInput || periodicNativeClock.HasValue)
                return false;
            if (!JournalSegmentBaseline.IsExploreMode(commandJournalSelections.ActivityType)
                && (commandJournalSelections.ActivityType != ActivityType.Activity || Simulator.ActivityRun?.AuthoredJournalStateRestorable != true))
                return false;
            ObservePeriodicJournalInputBoundary();
            return PeriodicCommandJournalAcceptingInputs;
        }

        private bool IsOriginalSinglePlayerLocomotive(MSTSLocomotive locomotive) => locomotive != null
            && ReferenceEquals(locomotive, Simulator.PlayerLocomotive)
            && ReferenceEquals(locomotive, Simulator.OriginalPlayerTrain?.LeadLocomotive)
            && !Simulator.TimetableMode && !MultiPlayerManager.IsMultiPlayer();

        private bool IsOriginalExploreLocomotive(MSTSLocomotive locomotive) => JournalSegmentBaseline.IsExploreMode(Simulator.ActivityType) && IsOriginalSinglePlayerLocomotive(locomotive);

        private bool IsOriginalDrivingJournalLocomotive(MSTSLocomotive locomotive) => IsOriginalSinglePlayerLocomotive(locomotive)
            && (JournalSegmentBaseline.IsExploreMode(Simulator.ActivityType) || (Simulator.ActivityType == ActivityType.Activity
                && (PeriodicCommandJournalAcceptingInputs || journalPlayback != null || executingReplay)));

        internal bool SupportsRecordedThrottle(MSTSLocomotive locomotive) => IsOriginalDrivingJournalLocomotive(locomotive) && locomotive.StandaloneJournalThrottleAvailable;

        internal bool SupportsRecordedReverser(MSTSLocomotive locomotive) => IsOriginalDrivingJournalLocomotive(locomotive) && locomotive is not MSTSSteamLocomotive;

        public void SetPlayerReverserPosition(MSTSLocomotive locomotive, MidpointDirection direction, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(locomotive);
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (direction is not (MidpointDirection.Reverse or MidpointDirection.N or MidpointDirection.Forward))
                throw new ArgumentOutOfRangeException(nameof(direction));
            if (!locomotive.CanSetDirection(direction))
                return;

            beforeApply();
            MarkManualHistoryIncomplete();
            if (!locomotive.CanSetDirection(direction))
                return;
            double clock = Simulator.ClockTime;
            bool supported = PeriodicCommandJournalAcceptingInputs && SupportsRecordedReverser(locomotive);
            bool valid = double.IsFinite(clock);
            CapturePeriodicCabInput(locomotive, supported, valid,
                supported && valid ? new ReverserPositionInput(clock) { Direction = direction } : null, nameof(SetPlayerReverserPosition));
            locomotive.ApplyDirection(direction);
        }

        private void ApplyJournalReverserPosition(MidpointDirection direction)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (direction is not (MidpointDirection.Reverse or MidpointDirection.N or MidpointDirection.Forward)
                || !SupportsRecordedReverser(locomotive) || !locomotive.CanSetDirection(direction))
                throw new InvalidDataException("Journal analog reverser does not match the recorded target or throttle state.");

            locomotive.ApplyDirection(direction);
        }

        internal bool SupportsRecordedEngineBrake(MSTSLocomotive locomotive) => IsOriginalDrivingJournalLocomotive(locomotive)
            && locomotive.CruiseControl == null && locomotive.EngineBrakeController?.BuiltInEngineBrake == true
            && (Simulator.ActivityType != ActivityType.Activity || locomotive.EngineBrakeController.IsValid());

        internal bool SupportsRecordedDynamicBrake(MSTSLocomotive locomotive) => IsOriginalDrivingJournalLocomotive(locomotive)
            && locomotive.StandaloneJournalDynamicBrakeAvailable;

        internal bool SupportsRecordedNotchedDynamicBrake(MSTSLocomotive locomotive) => IsOriginalDrivingJournalLocomotive(locomotive)
            && locomotive.NotchedJournalDynamicBrakeAvailable;

        private bool CanReplayThrottle(MSTSLocomotive locomotive) => SupportsRecordedThrottle(locomotive) && locomotive.ThrottleController.UpdateValue == 0;

        private bool CanJournalThrottleValue(MSTSLocomotive locomotive) => CanReplayThrottle(locomotive)
            && locomotive is MSTSDieselLocomotive && locomotive.TrainControlSystem.BuiltInVigilance && !locomotive.TrainControlSystem.HasOverspeedMonitor;

        internal void RecordLiveThrottleValue(MSTSLocomotive locomotive, float value)
        {
            if (executingReplay)
                return;

            bool supported = CanJournalThrottleValue(locomotive);
            bool valid = float.IsFinite(value) && value is >= 0 and <= 1 && double.IsFinite(Simulator.ClockTime);
            CapturePeriodicCabInput(locomotive, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                ? new JournalThrottleValueInput(Simulator.ClockTime, value) : null, nameof(MSTSLocomotive.SetThrottleValue));

            if (ReferenceEquals(locomotive, Simulator.PlayerLocomotive) && locomotive.ManualThrottleReplayAvailable && float.IsFinite(value))
                RecordAppliedReplayEntry(new ReplayEntry<ThrottleReplayRequest>(Simulator.ClockTime, new ThrottleReplayRequest { Action = ThrottleReplayAction.SetValue, Value = value }));
            else
                MarkManualHistoryIncomplete();
        }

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

        internal void RecordLiveNotchedDynamicBrakeKey(MSTSLocomotive locomotive, bool increase, bool pressed)
        {
            if (executingReplay)
                return;
            if (ReplayOwnsInput)
                TakeOverReplay();

            double clock = Simulator.ClockTime;
            bool valid = double.IsFinite(clock);
            bool supported = !locomotive.DynamicBrakeInterventionActive;
            CapturePeriodicCabInput(locomotive, supported, valid, supported && valid && PeriodicCommandJournalAcceptingInputs
                ? new NotchedDynamicBrakeKeyInput { ClockTime = clock, Increase = increase, Pressed = pressed, EngagementDelay = locomotive.DynamicBrakeDelayS }
                : null, nameof(RecordLiveNotchedDynamicBrakeKey));
            if (!supported || !valid)
                MarkManualHistoryIncomplete();
            else
                RecordAppliedReplayEntry(new ReplayEntry<BrakeHandleRequest>(clock, new BrakeHandleRequest
                {
                    Handle = BrakeHandle.Dynamic,
                    Action = pressed ? (increase ? BrakeHandleAction.StartIncrease : BrakeHandleAction.StartDecrease)
                        : (increase ? BrakeHandleAction.StopIncrease : BrakeHandleAction.StopDecrease),
                }));
        }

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
            if (!valid)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.InvalidInput, command);
            else if (commandJournalSelections == null || !ReferenceEquals(locomotive, periodicBrakeLocomotive) || !supported)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, command);
            else
                RecordPeriodicJournalInput(input);
        }

        private void RequireSnapshotReadyJournalCabControls(MSTSLocomotive locomotive)
        {
            RequireCabMultiPositionCutReady(locomotive);
            if (IsOriginalExploreLocomotive(locomotive) && locomotive.Train.Cars.Count == 1 && !CruiseJournalCutReady(locomotive))
                throw new InvalidOperationException("A journal baseline requires settled cruise controls with no active hold or automatic force.");
            if (locomotive.Train.ControlMode == TrainControlMode.OutOfControl)
                throw new InvalidOperationException("A journal baseline cannot restore an active out-of-control incident.");
            if (!MovingTablesReadyForJournalBaseline(Simulator))
                throw new InvalidOperationException("A journal baseline requires stationary, unoccupied moving tables and a player train on fixed track.");
            RequireSettledJournalGearBox(locomotive);
            if (locomotive is MSTSSteamLocomotive && (locomotive.ThrottleController.UpdateValue != 0 || SteamHandleCheckpointIncomplete(locomotive)))
                throw new InvalidOperationException("A journal baseline requires settled steam controls.");
            MSTSDieselLocomotive companion = FindJournalTransferCompanion(locomotive);
            if (companion != null && (!HasCheckpointReadyTransferEquipment((MSTSDieselLocomotive)locomotive) || !HasCheckpointReadyTransferEquipment(companion)))
                throw new InvalidOperationException("A two-diesel journal baseline requires settled power and brake equipment on both locomotives.");
            if (companion != null && (!HasRestorableJournalDieselFuel((MSTSDieselLocomotive)locomotive) || !HasRestorableJournalDieselFuel(companion)))
                throw new InvalidOperationException("A two-diesel journal baseline requires restorable fuel state on both locomotives.");
            if (RefillReplayInteractionActive || (locomotive is MSTSDieselLocomotive dieselRefill
                && (dieselRefill.FuelController.UpdateValue != 0 || dieselRefill.WaterController.UpdateValue != 0)))
                throw new InvalidOperationException("A journal baseline requires inactive refill controllers.");
            if (Simulator.Trains.Exists(train => train.UncoupledFrom != null))
                throw new InvalidOperationException("A journal baseline cannot restore an active uncoupling link.");
            foreach (TrainCar car in locomotive.Train.Cars)
                if (car is MSTSWagon wagon && wagon.BrakeSystemConvertedForSimplifiedControls)
                    throw new InvalidOperationException("A journal baseline cannot restore a brake system converted by Simplified Controls.");
            if (!EndOfTrainReadyForJournalBaseline(locomotive.Train))
                throw new InvalidOperationException("A journal baseline requires a settled, supported end-of-train device with emergency released.");
            if (PlayerTrainDoorsMoving())
                throw new InvalidOperationException("A journal baseline requires settled player train doors.");
            if (locomotive.TrainControlSystem.AlerterButtonPressed || locomotive.ManualHorn)
                throw new InvalidOperationException("A journal baseline requires the alerter button and manual horn to be released.");
            if (locomotive.BailOff || locomotive.TrainBrakeController.QuickReleaseButtonPressed || locomotive.TrainBrakeController.OverchargeButtonPressed)
                throw new InvalidOperationException("A journal baseline requires the brake buttons to be released.");
            if (locomotive.OdometerResetButtonPressed)
                throw new InvalidOperationException("A journal baseline requires the odometer reset button to be released.");
            if (locomotive.LocomotivePowerSupply?.MasterKey?.ShutoffTimerRunning == true)
                throw new InvalidOperationException("A journal baseline requires a settled master key.");
            RequireRestorableDieselRelayTiming(locomotive);
            if (locomotive.LocomotivePowerSupply is ScriptedLocomotivePowerSupply supply && supply.JournalPowerRequestsSupported
                && locomotive.Train.Cars.Count == 1
                && (supply.BatterySwitch?.Mode is BatterySwitch.ModeType.Switch or BatterySwitch.ModeType.PushButtons
                    || supply.ElectricTrainSupplySwitch?.Mode == ElectricTrainSupplySwitch.ModeType.Switch)
                && (livePowerButtons.Count != 0 || supply.BatterySwitch?.JournalCheckpointIncomplete == true
                    || (GetJournalDieselRelay(locomotive)?.UsesBuiltInAutomaticRelay != true && TractionSwitchCheckpointIncomplete())))
                throw new InvalidOperationException("A journal baseline requires settled player power controls.");
            if (CanJournalTractionSwitch(locomotive, locomotive.LocomotivePowerSupply, TractionSwitchDevice.TractionCutOffRelay)
                && (livePowerButtons.Count != 0 || TractionSwitchCheckpointIncomplete()))
                throw new InvalidOperationException("A journal baseline requires a settled traction cut-off relay.");
            if (locomotive is MSTSDieselLocomotive diesel && SupportsJournalDieselEngineToggle(diesel, diesel.LocomotivePowerSupply)
                && diesel.DieselEngines[0].State is DieselEngineState.Starting or DieselEngineState.Stopping)
                throw new InvalidOperationException("A journal baseline requires a settled diesel engine.");
            if (locomotive.StandaloneJournalThrottleAvailable && !locomotive.ThrottleController.HasRestorableReleasedThrottlePosition)
                throw new InvalidOperationException("A journal baseline requires a settled standalone throttle controller.");
            if (locomotive.EngineBrakeController is ScriptedBrakeController engineBrake && engineBrake.BuiltInEngineBrake
                && (engineBrake.UpdateValue != 0 || !float.IsFinite(engineBrake.CurrentValue) || !float.IsFinite(engineBrake.IntermediateValue)))
                throw new InvalidOperationException("A journal baseline requires a settled independent brake controller.");
            if (locomotive.BrakemanBrakeController is ScriptedBrakeController brakeman && brakeman.UsesBuiltInBrakeScript
                && (brakeman.UpdateValue != 0 || !float.IsFinite(brakeman.CurrentValue) || brakeman.CurrentValue != brakeman.IntermediateValue))
                throw new InvalidOperationException("A journal baseline requires a settled brakeman brake controller.");
            // A recorded uncouple can expose the notched controller to input later in this segment.
            if ((locomotive.StandaloneJournalDynamicBrakeAvailable && !locomotive.DynamicBrakeReadyForJournalBaseline)
                || (locomotive.NotchedJournalDynamicBrakeController && !locomotive.NotchedDynamicBrakeReadyForJournalBaseline))
                throw new InvalidOperationException("A journal baseline requires the standalone dynamic brake to be fully off.");
        }

        private void RequireRestorableCruiseAndCombinedDynamicBrake(MSTSLocomotive locomotive)
        {
            if (!IsOriginalExploreLocomotive(locomotive) || locomotive.Train.Cars.Count != 1)
                return;
            if (!CruiseJournalCutReady(locomotive))
                throw new InvalidOperationException("A journal baseline requires settled cruise controls.");
            if (locomotive.CombinedDynamicBrakeJournalEquipment && !locomotive.CombinedDynamicBrakeJournalStateReady)
                throw new InvalidOperationException("A journal baseline requires restorable combined dynamic-brake state.");
        }

        private static bool CruiseJournalCutReady(MSTSLocomotive locomotive) =>
            (!(HasCruiseInputJournalEquipment(locomotive) || locomotive.CabThrottleForceJournalEquipment)
                || locomotive.CruiseControl.CruiseInputJournalCutReady)
            && (!locomotive.CabThrottleSpeedKeyEquipment || locomotive.CruiseControl.CruiseInputJournalCutReady && locomotive.CruiseCabThrottleReadyForBaseline);

        private void AdvancePeriodicJournalStep(double elapsedClockSeconds, double expectedClock, Action<double> nativeStep)
        {
            if (!PeriodicCommandJournalActive)
            {
                nativeStep(elapsedClockSeconds);
                return;
            }

            periodicNativeClock = expectedClock;
            double expectedGameTime = Simulator.GameTime + elapsedClockSeconds;
            try
            {
                if (PeriodicCommandJournalAcceptingInputs && LiveMovingTableStateUnsupported)
                    InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
                if (recordsSlipperyTrackDraws && PeriodicCommandJournalAcceptingInputs)
                    slipperyTrackRecordingClock = Simulator.ClockTime;
                nativeStep(elapsedClockSeconds);
                ObservePeriodicCommandBoundary(expectedClock);
                if (!double.IsFinite(expectedGameTime) || Simulator.GameTime != expectedGameTime)
                    InvalidatePeriodicCommandJournal(CommandJournalStopReason.ClockDiscontinuity);
                if (PeriodicCommandJournalAcceptingInputs)
                {
                    if (periodicJournalTime.HasValue)
                        periodicJournalTime += elapsedClockSeconds;
                    if (recordedSlipperyTrackDraws == null)
                        periodicCommandJournal.RecordStep(elapsedClockSeconds);
                    else
                        periodicCommandJournal.RecordStepWithSlipperyTrackDraws(elapsedClockSeconds, recordedSlipperyTrackDraws);
                }
            }
            catch
            {
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
                throw;
            }
            finally
            {
                slipperyTrackRecordingClock = null;
                recordedSlipperyTrackDraws = null;
                periodicNativeClock = null;
            }
        }

        private void CommitPeriodicJournalBoundary(double expectedClock)
        {
            ObservePeriodicCommandBoundary(expectedClock);
            if (periodicCommandJournal != null && !CommandJournalFailure.HasValue)
                periodicCommandClock = expectedClock;
            periodicCommandJournal?.CommitAtBoundaryWithInterim(PeriodicCommitClock,
                periodicCommandJournal.InterimEnabled && Simulator.InterimCheckpointIntervalSeconds > 0 && Simulator.GameTime >= nextInterimCheckpoint
                    ? CaptureInterimCheckpoint : null, false);
        }
    }
}