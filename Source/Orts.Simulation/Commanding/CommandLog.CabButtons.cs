using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;

using Orts.Formats.Msts;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Brakes.MSTS;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private readonly Dictionary<(CabButton Button, CabButtonSource Source), MSTSLocomotive> liveCabButtons = new Dictionary<(CabButton Button, CabButtonSource Source), MSTSLocomotive>();
        private readonly Dictionary<CabButton, MSTSLocomotive> replayCabButtons = new Dictionary<CabButton, MSTSLocomotive>();

        public bool IsLiveCabButtonHeld(CabButton button, CabButtonSource source) => liveCabButtons.ContainsKey((button, source));

        public void SetCabButton(CabButton button, bool pressed, CabButtonSource source, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(beforeApply);
            CabButtonRequest request = new CabButtonRequest() { Button = button, Pressed = pressed };
            if (!request.PayloadValid() || !Enum.IsDefined(source))
                throw new ArgumentOutOfRangeException(nameof(button), request, "Invalid cab button input.");

            (CabButton button, CabButtonSource source) input = (button, source);
            MSTSLocomotive target;
            if (!pressed)
            {
                if (!liveCabButtons.Remove(input, out target))
                    return;
                if (liveCabButtons.Keys.Any(key => key.Button == button))
                    return;
            }
            else
            {
                target = Simulator.PlayerLocomotive;
                if (!SupportsCabButton(target, button) || !liveCabButtons.TryAdd(input, target))
                    return;
                if (liveCabButtons.Keys.Any(key => key.Button == button && key.Source != source))
                    return;
            }

            beforeApply();
            if (button == CabButton.Horn)
                CaptureVigilanceButton(target, VigilanceButton.Horn, pressed);
            else
                CaptureBrakeButton(target, button, pressed);
            ApplyCabButton(target, button, pressed);
            RecordAppliedReplayEntry(new ReplayEntry<CabButtonRequest>(Simulator.ClockTime, request));
        }

        private void CaptureBrakeButton(MSTSLocomotive target, CabButton button, bool pressed)
        {
            if (ReplayOwnsInput)
                TakeOverReplay();
            bool supported = CanJournalBrakeButton(target, button);
            double clock = Simulator.ClockTime;
            bool valid = double.IsFinite(clock);
            CapturePeriodicCabInput(target, supported, valid,
                supported && valid && PeriodicCommandJournalAcceptingInputs ? new BrakeButtonInput(clock) { Button = button, Pressed = pressed } : null,
                $"{button} ({(pressed ? "press" : "release")})");
        }

        private bool CanJournalBrakeButton(MSTSLocomotive target, CabButton button)
        {
            if (!IsOriginalDrivingJournalLocomotive(target) || target.TrainBrakeController?.TrainBrakeCaptureSupported != true
                || button is not (CabButton.BailOff or CabButton.QuickRelease or CabButton.Overcharge))
                return false;

            // Keyboard and RailDriver bail-off need no cab rendering; use the fitted brake system.
            // Keep existing Explore journals readable, including their more permissive button scope.
            return IsOriginalExploreLocomotive(target) || (target.TrainBrakeController.IsValid() && (button switch
            {
                CabButton.BailOff => target.BrakeSystem is AirSinglePipe and not SingleTransferPipe && target.EngineType != EngineType.Control,
                CabButton.QuickRelease => target.BrakeSystem is (AirSinglePipe and not SingleTransferPipe) or VacuumSinglePipe,
                CabButton.Overcharge => target.BrakeSystem is AirSinglePipe and not SingleTransferPipe,
                _ => false,
            }));
        }

        private void ApplyJournalBrakeButton(BrakeButtonInput input)
        {
            MSTSLocomotive target = journalPlayback.ResolveController(Simulator);
            if (!CanJournalBrakeButton(target, input.Button))
                throw new InvalidDataException("Journal brake button requires matching built-in brake equipment on the original player lead.");
            ApplyReplayCabButton(new CabButtonRequest { Button = input.Button, Pressed = input.Pressed });
        }

        private void ApplyReplayCabButton(CabButtonRequest request)
        {
            if (request?.PayloadValid() != true)
                throw new InvalidDataException("Invalid replay cab button input.");

            if (request.Pressed == false)
            {
                if (!replayCabButtons.Remove(request.Button, out MSTSLocomotive owner))
                    throw new InvalidDataException("Replay released a cab button that was not held.");
                ApplyCabButton(owner, request.Button, pressed: false);
                return;
            }

            MSTSLocomotive target = Simulator.PlayerLocomotive;
            if (!SupportsCabButton(target, request.Button) || !replayCabButtons.TryAdd(request.Button, target))
                throw new InvalidDataException("Replay cab button has no matching receiver or is already held.");
            ApplyCabButton(target, request.Button, pressed: true);
        }

        public void ReleaseLiveCabButtons(MSTSLocomotive target)
        {
            ArgumentNullException.ThrowIfNull(target);

            if (target.TrainControlSystem.AlerterButtonPressed && !ReferenceEquals(target, replayAlerterTarget))
            {
                MarkReplayHistoryUnavailable();
                ApplyAlerterButton(target, false);
            }

            if (liveCabButtons.Count == 0)
                return;

            (CabButton Button, CabButtonSource Source)[] inputs = liveCabButtons.Where(pair => ReferenceEquals(pair.Value, target)).Select(pair => pair.Key).ToArray();
            foreach ((CabButton Button, CabButtonSource Source) input in inputs)
                liveCabButtons.Remove(input);
            foreach (CabButton button in inputs.Select(input => input.Button).Distinct())
            {
                MarkReplayHistoryUnavailable();
                ApplyCabButton(target, button, pressed: false);
            }
        }

        private void InterruptReplayCabButtons()
        {
            if (replayCabButtons.Count == 0)
                return;

            foreach (KeyValuePair<CabButton, MSTSLocomotive> button in replayCabButtons)
                ApplyCabButton(button.Value, button.Key, pressed: false);
            replayCabButtons.Clear();
            MarkManualHistoryIncomplete();
        }

        private static bool SupportsCabButton(MSTSLocomotive target, CabButton button) => target != null
            && (button is CabButton.BailOff or CabButton.Horn || target.TrainBrakeController != null);

        private static void ApplyCabButton(MSTSLocomotive target, CabButton button, bool pressed)
        {
            switch (button)
            {
                case CabButton.Horn:
                    target.ManualHorn = pressed;
                    if (pressed)
                    {
                        target.AlerterReset(TCSEvent.HornActivated);
                        Simulator.Instance.HazardManager.Horn();
                    }
                    break;
                case CabButton.BailOff:
                    target.ApplyCabBailOff(pressed);
                    break;
                case CabButton.QuickRelease:
                    target.TrainBrakeController.QuickReleaseButtonPressed = pressed;
                    break;
                case CabButton.Overcharge:
                    target.TrainBrakeController.OverchargeButtonPressed = pressed;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(button));
            }
        }
    }
}