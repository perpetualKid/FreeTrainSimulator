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

        public void SetAlerterButton(bool pressed)
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            PrepareManualOnlyInput(pressed ? "Alerter (press)" : "Alerter (release)");
            ApplyAlerterButton(target, pressed);
            RecordSafetyControl(SafetyControl.Alerter, pressed);
        }

        public void ToggleEmergencyPushButton()
        {
            MSTSLocomotive target = ResolveCabSwitchTarget();
            if (target.TrainBrakeController == null)
                throw new InvalidOperationException("Emergency push button requires a train brake controller.");

            PrepareManualOnlyInput(nameof(ToggleEmergencyPushButton));
            bool pressed = !target.EmergencyButtonPressed;
            ApplyEmergencyPushButton(target, pressed);
            RecordSafetyControl(SafetyControl.EmergencyPushButton, pressed);
        }

        private void RecordSafetyControl(SafetyControl control, bool pressed) => RecordAppliedReplayEntry(
            new ReplayEntry<SafetyControlRequest>(Simulator.ClockTime, new SafetyControlRequest { Control = control, Pressed = pressed }));

        private void ApplyReplaySafetyControl(SafetyControlRequest request)
        {
            if (request?.IsValid() != true || Simulator.PlayerLocomotive is not MSTSLocomotive target)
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