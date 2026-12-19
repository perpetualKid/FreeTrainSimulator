using System;
using System.Collections.Generic;
using System.IO;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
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
    }
}