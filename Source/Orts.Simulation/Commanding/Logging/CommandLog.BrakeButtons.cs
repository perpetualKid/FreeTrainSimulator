using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Logging
{
    public partial class CommandLog
    {
        private readonly Dictionary<(BrakeButton Button, BrakeButtonSource Source), MSTSLocomotive> liveBrakeButtons = new();
        private readonly Dictionary<BrakeButton, MSTSLocomotive> replayBrakeButtons = new();

        public void SetBrakeButton(BrakeButton button, bool pressed, BrakeButtonSource source, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(beforeApply);
            BrakeButtonRequest request = new() { Button = button, Pressed = pressed };
            if (!request.IsValid() || !Enum.IsDefined(source))
                throw new ArgumentOutOfRangeException(nameof(button), request, "Invalid brake button input.");

            (BrakeButton button, BrakeButtonSource source) input = (button, source);
            MSTSLocomotive target;
            if (!pressed)
            {
                if (!liveBrakeButtons.Remove(input, out target))
                    return;
                if (liveBrakeButtons.Keys.Any(key => key.Button == button))
                    return;
            }
            else
            {
                target = Simulator.PlayerLocomotive;
                if (!SupportsBrakeButton(target, button) || !liveBrakeButtons.TryAdd(input, target))
                    return;
                if (liveBrakeButtons.Keys.Any(key => key.Button == button && key.Source != source))
                    return;
            }

            beforeApply();
            PrepareManualOnlyInput();
            ApplyBrakeButton(target, button, pressed);
            RecordAppliedReplayEntry(new ReplayEntry<BrakeButtonRequest>(Simulator.ClockTime, request));
        }

        private void ApplyReplayBrakeButton(BrakeButtonRequest request)
        {
            if (request?.IsValid() != true)
                throw new InvalidDataException("Invalid replay brake button input.");

            if (request.Pressed == false)
            {
                if (!replayBrakeButtons.Remove(request.Button, out MSTSLocomotive owner))
                    throw new InvalidDataException("Replay released a brake button that was not held.");
                ApplyBrakeButton(owner, request.Button, pressed: false);
                return;
            }

            MSTSLocomotive target = Simulator.PlayerLocomotive;
            if (!SupportsBrakeButton(target, request.Button) || !replayBrakeButtons.TryAdd(request.Button, target))
                throw new InvalidDataException("Replay brake button has no matching receiver or is already held.");
            ApplyBrakeButton(target, request.Button, pressed: true);
        }

        public void ReleaseLiveBrakeButtons(MSTSLocomotive target)
        {
            if (liveBrakeButtons.Count == 0)
                return;

            (BrakeButton Button, BrakeButtonSource Source)[] inputs = liveBrakeButtons.Where(pair => ReferenceEquals(pair.Value, target)).Select(pair => pair.Key).ToArray();
            foreach ((BrakeButton Button, BrakeButtonSource Source) input in inputs)
                liveBrakeButtons.Remove(input);
            foreach (BrakeButton button in inputs.Select(input => input.Button).Distinct())
            {
                MarkReplayHistoryUnavailable();
                ApplyBrakeButton(target, button, pressed: false);
            }
        }

        private void InterruptReplayBrakeButtons()
        {
            if (replayBrakeButtons.Count == 0)
                return;

            foreach (KeyValuePair<BrakeButton, MSTSLocomotive> button in replayBrakeButtons)
                ApplyBrakeButton(button.Value, button.Key, pressed: false);
            replayBrakeButtons.Clear();
            MarkManualHistoryIncomplete();
        }

        private static bool SupportsBrakeButton(MSTSLocomotive target, BrakeButton button) => target != null
            && (button == BrakeButton.BailOff || target.TrainBrakeController != null);

        private static void ApplyBrakeButton(MSTSLocomotive target, BrakeButton button, bool pressed)
        {
            switch (button)
            {
                case BrakeButton.BailOff:
                    target.SetBailOff(pressed);
                    break;
                case BrakeButton.QuickRelease:
                    target.TrainBrakeController.QuickReleaseButtonPressed = pressed;
                    break;
                case BrakeButton.Overcharge:
                    target.TrainBrakeController.OverchargeButtonPressed = pressed;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(button));
            }
        }
    }
}