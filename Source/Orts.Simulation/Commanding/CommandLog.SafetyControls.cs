using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private MSTSLocomotive replayAlerterTarget;

        public void SetLiveCabOccupancy(bool insideCab)
        {
            if (Simulator.PlayerIsInCab == insideCab)
                return;

            if (PeriodicCommandJournalAcceptingInputs && commandJournalSelections != null)
            {
                ObservePeriodicJournalInputBoundary();
                if (PeriodicCommandJournalAcceptingInputs)
                    RecordPeriodicJournalInput(new CabOccupancyInput(Simulator.ClockTime) { InsideCab = insideCab });
            }
            Simulator.PlayerIsInCab = insideCab;
        }

        public void SetAlerterButton(bool pressed)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            CaptureVigilanceButton(target, VigilanceButton.Alerter, pressed);
            ApplyAlerterButton(target, pressed);
            RecordSafetyControl(SafetyControl.Alerter, pressed);
        }

        public void ResetLiveCabVigilance(MSTSLocomotive target)
        {
            ArgumentNullException.ThrowIfNull(target);
            brakeJournalRecording?.Invalidate("An unsupported command was applied.");
            if (CameraAffectsAlerter)
                RecordCameraActivity();
            bool valid = double.IsFinite(Simulator.ClockTime);
            CapturePeriodicCabInput(target, IsOriginalDrivingJournalLocomotive(target) && CanJournalVigilance(target, commandJournalSelections != null), valid,
                valid && PeriodicCommandJournalAcceptingInputs ? new VigilanceResetInput(Simulator.ClockTime) : null, nameof(ResetLiveCabVigilance));
            target.AlerterReset();
        }

        private void CaptureVigilanceButton(MSTSLocomotive target, VigilanceButton button, bool pressed)
        {
            if (executingReplay)
                return;
            brakeJournalRecording?.Invalidate("An unsupported command was applied.");
            if (ReplayOwnsInput)
                TakeOverReplay();

            bool valid = double.IsFinite(Simulator.ClockTime);
            CapturePeriodicCabInput(target, IsOriginalDrivingJournalLocomotive(target) && CanJournalVigilance(target, commandJournalSelections != null), valid,
                valid && PeriodicCommandJournalAcceptingInputs ? new VigilanceButtonInput(Simulator.ClockTime) { Button = button, Pressed = pressed } : null,
                $"{button} ({(pressed ? "press" : "release")})");
        }

        private void ApplyJournalVigilanceButton(VigilanceButtonInput input)
        {
            _ = ResolveJournalVigilanceTarget();
            switch (input.Button)
            {
                case VigilanceButton.Alerter:
                    ApplyReplaySafetyControl(new SafetyControlRequest { Control = SafetyControl.Alerter, Pressed = input.Pressed });
                    break;
                case VigilanceButton.Horn:
                    ApplyReplayCabButton(new CabButtonRequest { Button = CabButton.Horn, Pressed = input.Pressed });
                    break;
                default:
                    throw new InvalidDataException($"Unsupported journal vigilance button: {input.Button}.");
            }
        }

        private bool CanJournalVigilance(MSTSLocomotive target, bool recordedCadence) =>
            !CameraAffectsAlerter || (recordedCadence && target.TrainControlSystem.BuiltInVigilance);

        private MSTSLocomotive ResolveJournalVigilanceTarget()
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            return CanJournalVigilance(target, HasRecordedJournalCadence) ? target
                : throw new InvalidDataException("External vigilance playback requires recorded cadence and the built-in monitor.");
        }

        public void ToggleEmergencyPushButton()
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            if (target.TrainBrakeController == null)
                throw new InvalidOperationException("Emergency push button requires a train brake controller.");

            bool pressed = !target.EmergencyButtonPressed;
            CaptureLiveCabSwitch(target, pressed ? CabSwitchAction.EmergencyPushButtonPressed : CabSwitchAction.EmergencyPushButtonReleased, nameof(ToggleEmergencyPushButton));
            ApplyEmergencyPushButton(target, pressed);
            RecordSafetyControl(SafetyControl.EmergencyPushButton, pressed);
        }

        private void RecordSafetyControl(SafetyControl control, bool pressed) => RecordAppliedReplayEntry(
            new ReplayEntry<SafetyControlRequest>(Simulator.ClockTime, new SafetyControlRequest { Control = control, Pressed = pressed }));

        private void ApplyReplaySafetyControl(SafetyControlRequest request)
        {
            if (request?.PayloadValid() != true || Simulator.PlayerLocomotive is not MSTSLocomotive target)
                throw new InvalidDataException("Safety control replay requires a valid request and a player locomotive.");

            if (request.Control == SafetyControl.Alerter)
            {
                if (replayAlerterTarget != null && !ReferenceEquals(replayAlerterTarget, target))
                {
                    InterruptReplayAlerter();
                    throw new InvalidDataException("The player locomotive changed while the replay held the alerter button.");
                }
                ApplyAlerterButton(target, request.Pressed.Value);
                replayAlerterTarget = request.Pressed.Value ? target : null;
            }
            else
            {
                if (target.TrainBrakeController == null)
                    throw new InvalidDataException("Emergency push button replay requires a train brake controller.");
                ApplyEmergencyPushButton(target, request.Pressed.Value);
            }
        }

        private void InterruptReplayAlerter()
        {
            if (replayAlerterTarget == null)
                return;

            MSTSLocomotive target = replayAlerterTarget;
            replayAlerterTarget = null;
            ApplyAlerterButton(target, false);
            MarkManualHistoryIncomplete();
        }

        private static void ApplyAlerterButton(MSTSLocomotive target, bool pressed)
        {
            if (pressed)
                target.SignalEvent(TrainEvent.VigilanceAlarmReset);
            target.AlerterPressed(pressed);
        }

        private static void ApplyEmergencyPushButton(MSTSLocomotive target, bool pressed)
        {
            target.EmergencyButtonPressed = pressed;
            target.TrainBrakeController.EmergencyBrakingPushButton = pressed;
        }
    }
}