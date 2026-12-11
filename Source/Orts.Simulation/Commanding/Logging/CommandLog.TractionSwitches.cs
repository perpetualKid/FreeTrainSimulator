using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

namespace Orts.Simulation.Commanding.Logging
{
    public partial class CommandLog
    {
        private readonly Dictionary<(TractionSwitchDevice Device, TractionSwitchAction Release), (ILocomotivePowerSupply Target, bool FromCab)> liveTractionButtons = new();
        private readonly Dictionary<(TractionSwitchDevice Device, TractionSwitchAction Release), ILocomotivePowerSupply> replayTractionButtons = new();

        public void SetTractionSwitchInput(TractionSwitchDevice device, TractionSwitchAction action, Action beforeApply) =>
            SetLiveTractionSwitchInput(device, action, TractionSwitchAction.None, false, beforeApply);

        public void PressTractionSwitchCloseButton(TractionSwitchDevice device, TractionSwitchAction order, Action beforeApply) =>
            SetLiveTractionSwitchInput(device, TractionSwitchAction.PressCloseButton, order, false, beforeApply);

        public void SetCabTractionSwitchInput(TractionSwitchDevice device, TractionSwitchAction action, TractionSwitchAction precedingOrder, Action beforeApply) =>
            SetLiveTractionSwitchInput(device, action, precedingOrder, true, beforeApply);

        private void SetLiveTractionSwitchInput(TractionSwitchDevice device, TractionSwitchAction action, TractionSwitchAction precedingOrder, bool fromCab, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(beforeApply);
            TractionSwitchRequest request = new TractionSwitchRequest { Device = device, Action = action };
            if (!request.IsValid())
                throw new ArgumentOutOfRangeException(nameof(action), request, "Invalid traction-switch input.");
            if (precedingOrder is not (TractionSwitchAction.None or TractionSwitchAction.CloseOrder or TractionSwitchAction.OpenOrder))
                throw new ArgumentOutOfRangeException(nameof(precedingOrder));

            TractionSwitchAction release = TractionSwitchRequest.ButtonRelease(action);
            (TractionSwitchDevice device, TractionSwitchAction release) button = (device, release);
            ILocomotivePowerSupply target;

            if (action == release)
            {
                if (!liveTractionButtons.TryGetValue(button, out var owner) || owner.FromCab != fromCab)
                    return;
                target = owner.Target;
            }
            else
            {
                target = FindTractionSwitchTarget(device);
                if (target == null || release != TractionSwitchAction.None && liveTractionButtons.ContainsKey(button))
                    return;
            }

            beforeApply();
            PrepareManualOnlyInput();

            if (precedingOrder != TractionSwitchAction.None)
                ApplyAndRecord(new TractionSwitchRequest { Device = device, Action = precedingOrder });
            ApplyAndRecord(request);

            if (action == release)
                liveTractionButtons.Remove(button);
            else if (release != TractionSwitchAction.None)
                liveTractionButtons.Add(button, (target, fromCab));

            void ApplyAndRecord(TractionSwitchRequest applied)
            {
                target.HandleEvent(TractionSwitchEvent(applied.Device, applied.Action));
                RecordAppliedReplayEntry(new ReplayEntry<TractionSwitchRequest>(Simulator.ClockTime, applied));
            }
        }

        private void ApplyReplayTractionSwitch(TractionSwitchRequest request)
        {
            if (request?.IsValid() != true)
                throw new InvalidDataException("Invalid replay traction-switch input.");

            TractionSwitchAction release = TractionSwitchRequest.ButtonRelease(request.Action);
            (TractionSwitchDevice Device, TractionSwitchAction release) button = (request.Device, release);
            ILocomotivePowerSupply target;

            if (request.Action == release)
            {
                if (!replayTractionButtons.TryGetValue(button, out target))
                    throw new InvalidDataException("Replay released a traction-switch button that was not held.");
            }
            else
            {
                if (release != TractionSwitchAction.None && replayTractionButtons.ContainsKey(button))
                    throw new InvalidDataException("Replay pressed a traction-switch button that was already held.");

                target = FindTractionSwitchTarget(request.Device)
                    ?? throw new InvalidDataException("Traction-switch input requires a matching player locomotive power supply.");
            }
            target.HandleEvent(TractionSwitchEvent(request.Device, request.Action));
            if (request.Action == release)
                replayTractionButtons.Remove(button);
            else if (release != TractionSwitchAction.None)
                replayTractionButtons.Add(button, target);
        }

        private ILocomotivePowerSupply FindTractionSwitchTarget(TractionSwitchDevice device)
        {
            ILocomotivePowerSupply supply = Simulator.PlayerLocomotive?.LocomotivePowerSupply;
            return (device, supply) switch
            {
                (TractionSwitchDevice.CircuitBreaker, ScriptedElectricPowerSupply electric) when electric.CircuitBreaker != null => electric,
                (TractionSwitchDevice.TractionCutOffRelay, ScriptedDieselPowerSupply diesel) when diesel.TractionCutOffRelay != null => diesel,
                _ => null,
            };
        }

        private void InterruptReplayTractionSwitches()
        {
            if (replayTractionButtons.Count == 0)
                return;

            foreach (var button in replayTractionButtons)
                button.Value.HandleEvent(TractionSwitchEvent(button.Key.Device, button.Key.Release));
            replayTractionButtons.Clear();
            MarkManualHistoryIncomplete();
        }

        private bool TractionSwitchCheckpointIncomplete() => Simulator.PlayerLocomotive?.Train?.Cars.OfType<MSTSLocomotive>().Any(locomotive =>
            locomotive.LocomotivePowerSupply switch
            {
                ScriptedElectricPowerSupply electric => electric.TractionReplayCheckpointIncomplete,
                ScriptedDieselPowerSupply diesel => diesel.TractionReplayCheckpointIncomplete,
                _ => false,
            }) == true;

        public bool CanReplayTractionSwitchCheckpoint() => !CommandList.Any(entry => entry is ReplayEntry<TractionSwitchRequest>)
            || !TractionSwitchCheckpointIncomplete();

        private static PowerSupplyEvent TractionSwitchEvent(TractionSwitchDevice device, TractionSwitchAction action) => (device, action) switch
        {
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.CloseOrder) => PowerSupplyEvent.CloseCircuitBreaker,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.OpenOrder) => PowerSupplyEvent.OpenCircuitBreaker,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.PressCloseButton) => PowerSupplyEvent.CloseCircuitBreakerButtonPressed,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.ReleaseCloseButton) => PowerSupplyEvent.CloseCircuitBreakerButtonReleased,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.PressOpenButton) => PowerSupplyEvent.OpenCircuitBreakerButtonPressed,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.ReleaseOpenButton) => PowerSupplyEvent.OpenCircuitBreakerButtonReleased,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.GiveClosingAuthorization) => PowerSupplyEvent.GiveCircuitBreakerClosingAuthorization,
            (TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.RemoveClosingAuthorization) => PowerSupplyEvent.RemoveCircuitBreakerClosingAuthorization,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.CloseOrder) => PowerSupplyEvent.CloseTractionCutOffRelay,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.OpenOrder) => PowerSupplyEvent.OpenTractionCutOffRelay,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.PressCloseButton) => PowerSupplyEvent.CloseTractionCutOffRelayButtonPressed,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.ReleaseCloseButton) => PowerSupplyEvent.CloseTractionCutOffRelayButtonReleased,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.PressOpenButton) => PowerSupplyEvent.OpenTractionCutOffRelayButtonPressed,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.ReleaseOpenButton) => PowerSupplyEvent.OpenTractionCutOffRelayButtonReleased,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.GiveClosingAuthorization) => PowerSupplyEvent.GiveTractionCutOffRelayClosingAuthorization,
            (TractionSwitchDevice.TractionCutOffRelay, TractionSwitchAction.RemoveClosingAuthorization) => PowerSupplyEvent.RemoveTractionCutOffRelayClosingAuthorization,
            _ => throw new InvalidDataException("Invalid traction-switch device or action."),
        };
    }
}