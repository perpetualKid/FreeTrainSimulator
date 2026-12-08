using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

namespace Orts.Simulation.Commanding.Logging
{
    public partial class CommandLog
    {
        private BrakeJournalRecording brakeJournalRecording;
        private BrakeJournalPlayback brakeJournalPlayback;
        private MSTSLocomotive periodicBrakeLocomotive;

        private (Action ConfirmBaseline, Func<bool> TargetsMatch) PrepareCommandJournalCapture(bool recoverable)
        {
            MSTSLocomotive locomotive = GetIdleBrakeJournalTarget(true);
            if (recoverable)
                RequireSnapshotReadyJournalCabControls(locomotive);
            if (Simulator.TimetableMode || Simulator.ActivityRun != null || Simulator.OriginalPlayerTrain?.LeadLocomotive != locomotive)
                throw new InvalidOperationException("Periodic brake journaling requires the original player locomotive in single-player explore mode.");
            ScriptedBrakeController controller = locomotive.TrainBrakeController;
            MSTSNotchController throttleController = locomotive.ThrottleController;
            ScriptedBrakeController engineBrakeController = locomotive.EngineBrakeController;
            MSTSNotchController dynamicBrakeController = locomotive.DynamicBrakeController;
            return (ConfirmBaseline, TargetsMatch);

            void ConfirmBaseline()
            {
                if (!ReferenceEquals(locomotive, GetIdleBrakeJournalTarget(true)) || !TargetsMatch())
                    throw new InvalidOperationException("The train-brake target changed while the command journal baseline was being initialized.");
                if (recoverable)
                    RequireSnapshotReadyJournalCabControls(locomotive);
                periodicBrakeLocomotive = locomotive;
            }

            bool TargetsMatch() => ReferenceEquals(locomotive, Simulator.PlayerLocomotive)
                && ReferenceEquals(locomotive, Simulator.OriginalPlayerTrain?.LeadLocomotive)
                && ReferenceEquals(controller, locomotive.TrainBrakeController)
                && (!recoverable || ReferenceEquals(throttleController, locomotive.ThrottleController))
                && (!recoverable || ReferenceEquals(engineBrakeController, locomotive.EngineBrakeController))
                && (!recoverable || ReferenceEquals(dynamicBrakeController, locomotive.DynamicBrakeController))
                && controller.TrainBrakeCaptureSupported;
        }

        // Start/load at an idle simulation boundary; the caller owns the stream and serializes lifecycle calls.
        internal async Task StartBrakeJournalAsync(FileStream stream, Guid sessionId, Guid baselineId, CancellationToken cancellationToken)
        {
            MSTSLocomotive locomotive = GetIdleBrakeJournalTarget();
            double clock = Simulator.ClockTime;
            ReplayJournalFile writer = await ReplayJournalFile.CreateAsync(stream, sessionId, baselineId, clock, cancellationToken).ConfigureAwait(false);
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
            return (brakeJournalRecording ?? throw new InvalidOperationException("No brake journal is recording.")).CommitAsync(Simulator, ReplayJournalRecoveryFile.ResolvePath(recoveryPath), cancellationToken);
        }

        internal void StopBrakeJournal()
        {
            if (brakeJournalRecording?.CommitInProgress == true)
                throw new InvalidOperationException("Wait for the in-flight brake journal commit before stopping.");
            brakeJournalRecording = null;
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
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand);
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
            
            ReplayJournalRecovery recovery = await ReplayJournalRecoveryFile.ReadAsync(ReplayJournalRecoveryFile.ResolvePath(recoveryPath), cancellationToken).ConfigureAwait(false);

            return !string.Equals(recovery.RouteHierarchy, Simulator.RouteModel.Hierarchy(), StringComparison.OrdinalIgnoreCase)
                ? throw new InvalidDataException("Recovery snapshot is for a different route.")
                : await LoadBrakeJournalCoreAsync(path, recovery.Checkpoint.BaselineId, recovery, cancellationToken).ConfigureAwait(false);
        }

        private async Task<bool> LoadBrakeJournalCoreAsync(string path, Guid baselineId, ReplayJournalRecovery recovery, CancellationToken cancellationToken)
        {
            ReplayJournalCheckpoint checkpoint = recovery?.Checkpoint;
            MSTSLocomotive locomotive = recovery == null ? GetIdleBrakeJournalTarget() : null;
            ScriptedBrakeController controller = locomotive?.TrainBrakeController;
            (ReplayJournalScan scan, Queue<ReplayJournalBatch> batches, bool checkpointFound) = await StageBrakeJournalAsync(path, checkpoint, cancellationToken).ConfigureAwait(false);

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
                Simulator.SetCommandReceivers();
            }

            if (batches.Count > 0 || checkpoint != null)
            {
                MarkReplayHistoryUnavailable();
                brakeJournalPlayback = new BrakeJournalPlayback(locomotive, batches);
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
            CommandJournalStartupBaseline baseline = await CommandJournalStartupBaseline.ReadAsync(baselinePath, cancellationToken).ConfigureAwait(false);
            (ReplayJournalScan scan, Queue<ReplayJournalBatch> batches, _) = await StageBrakeJournalAsync(path, null, cancellationToken).ConfigureAwait(false);
            if (scan.Header.SessionId != baseline.SessionId || scan.Header.BaselineId != baseline.BaselineId || scan.Header.ClockTime != baseline.ClockTime)
                throw new InvalidDataException("The journal header does not match the startup baseline.");

            Simulator simulator = await RestoreJournalStartupBaselineAsync(baseline, initializeSimulator, cancellationToken).ConfigureAwait(false);
            simulator.Log.brakeJournalPlayback = new BrakeJournalPlayback(simulator.PlayerLocomotive, batches);
            return (simulator, scan.IncompleteTail);
        }

        private static async Task<Simulator> RestoreJournalStartupBaselineAsync(CommandJournalStartupBaseline baseline, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Simulator simulator = await initializeSimulator(CommandJournalStartupBaseline.DetachSelections(baseline.ProfileSelections), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            
            if (simulator == null || simulator.PlayerLocomotive != null || MultiPlayerManager.IsMultiPlayer() || simulator.TimetableMode || simulator.ActivityRun != null)
                throw new InvalidOperationException("Startup recovery requires a fresh single-player Explore simulator.");

            if (!CommandJournalStartupBaseline.MatchesExploreSelections(simulator, baseline.ProfileSelections)
                || !string.Equals(simulator.RouteModel.Hierarchy(), baseline.RouteHierarchy, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The initialized Explore route or path does not match the startup baseline.");

            simulator.BeforeRestore(baseline.PathName, baseline.InitialLocation);
            await simulator.Restore(baseline.Snapshot).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            MSTSLocomotive locomotive = simulator.OriginalPlayerTrain?.LeadLocomotive;
            ScriptedBrakeController controller = locomotive?.TrainBrakeController;

            if (controller == null || !controller.TrainBrakeCaptureSupported || controller.TrainBrakeInteractionActive)
                throw new InvalidDataException("The startup baseline does not contain an idle built-in train brake.");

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
            simulator.SetCommandReceivers();
            simulator.Log.MarkReplayHistoryUnavailable();
            return simulator;
        }

        private static async Task<(ReplayJournalScan Scan, Queue<ReplayJournalBatch> Batches, bool CheckpointFound)> StageBrakeJournalAsync(string path, ReplayJournalCheckpoint checkpoint, CancellationToken cancellationToken)
        {
            Queue<ReplayJournalBatch> batches = new Queue<ReplayJournalBatch>();
            int batchCount = 0;
            int inputCount = 0;
            bool checkpointFound = false;
            ReplayJournalScan scan = await ReplayJournalFile.ScanAsync(path, batch =>
            {
                foreach (IReplayJournalInput input in batch.Inputs)
                    if (input is not JournalBrakeInput)
                        throw new InvalidDataException("Brake-only playback does not support this journal input.");
                inputCount += batch.Inputs.Count;
                if (++batchCount > CommandJournalRecovery.MaxRetainedBatches || inputCount > CommandJournalRecovery.MaxRetainedInputs)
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
            BrakeJournalPlayback playback = brakeJournalPlayback ?? throw new InvalidOperationException("No brake journal is loaded.");
            if (ReplayActive || Simulator.GamePaused)
                throw new InvalidOperationException("The previous batch must be complete and simulation unpaused.");
            _ = playback.ResolveController(Simulator);
            if (!playback.Batches.TryDequeue(out ReplayJournalBatch batch))
                return false;
            Collection<IReplayEntry> entries = new Collection<IReplayEntry>();
            foreach (IReplayJournalInput input in batch.Inputs)
                entries.Add(input);
            entries.Add(new ReplayJournalBoundary(batch.ClockTime));
            BeginReplay(entries, false, 0);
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

        private sealed class ReplayJournalBoundary : IReplayEntry
        {
            public double ClockTime { get; }

            internal ReplayJournalBoundary(double clockTime)
            {
                ClockTime = clockTime;
            }
        }

        private sealed class BrakeJournalPlayback
        {
            private readonly MSTSLocomotive locomotive;
            private readonly ScriptedBrakeController controller;
            private readonly MSTSNotchController throttleController;
            private readonly ScriptedBrakeController engineBrakeController;
            private readonly MSTSNotchController dynamicBrakeController;

            internal Queue<ReplayJournalBatch> Batches { get; }

            internal BrakeJournalPlayback(MSTSLocomotive locomotive, Queue<ReplayJournalBatch> batches)
            {
                this.locomotive = locomotive;
                controller = locomotive.TrainBrakeController;
                throttleController = locomotive.ThrottleController;
                engineBrakeController = locomotive.EngineBrakeController;
                dynamicBrakeController = locomotive.DynamicBrakeController;
                Batches = batches;
            }

            internal MSTSLocomotive ResolveController(Simulator simulator)
            {
                return MultiPlayerManager.IsMultiPlayer() || !ReferenceEquals(locomotive, simulator.PlayerLocomotive) || !ReferenceEquals(controller, locomotive.TrainBrakeController)
                    || !controller.TrainBrakeCaptureSupported
                    ? throw new InvalidDataException("The brake journal playback target changed.")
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
            private readonly ReplayJournalFile writer;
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

            internal BrakeJournalRecording(ReplayJournalFile writer, string journalPath, MSTSLocomotive locomotive, double clock)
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
                if (inputs.Count == ReplayJournalFile.MaxInputsPerBatch || (value.HasValue && !float.IsFinite(value.Value)))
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
                ReplayJournalCheckpoint checkpoint = new ReplayJournalCheckpoint(writer.Header.SessionId, writer.Header.BaselineId,
                    writer.NextBatchNumber, lastObservedClock, capture);
                // Native snapshot collection may complete asynchronously. Do not return control to the simulation until it is serialized.
                SimulatorSaveState snapshot = simulator.Snapshot().AsTask().GetAwaiter().GetResult();
                return ReplayJournalRecoveryFile.Freeze(new ReplayJournalRecovery(checkpoint, simulator.RouteModel.Hierarchy(), simulator.PathName, simulator.InitialLocation, snapshot));
            }

            private async Task PublishRecoveryAsync(CancellationToken cancellationToken)
            {
                await journalWrite.ConfigureAwait(false);
                await ReplayJournalRecoveryFile.PublishAsync(frozenRecoveryPath, frozenRecovery, cancellationToken).ConfigureAwait(false);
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