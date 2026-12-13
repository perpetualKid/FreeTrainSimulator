using System;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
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
            ApplyLivePowerInput(FindTractionSwitchTarget(device), TractionSwitchEvent(device, action),
                release == TractionSwitchAction.None ? null : TractionSwitchEvent(device, release), fromCab ? PowerInputSource.Cab : PowerInputSource.Keyboard, beforeApply, target =>
            {
                if (precedingOrder != TractionSwitchAction.None)
                {
                    target.HandleEvent(TractionSwitchEvent(device, precedingOrder));
                    RecordAppliedReplayEntry(new ReplayEntry<TractionSwitchRequest>(Simulator.ClockTime, new TractionSwitchRequest { Device = device, Action = precedingOrder }));
                }
                target.HandleEvent(TractionSwitchEvent(device, action));
                RecordAppliedReplayEntry(new ReplayEntry<TractionSwitchRequest>(Simulator.ClockTime, request));
            }, false);
        }

        private void ApplyReplayTractionSwitch(TractionSwitchRequest request)
        {
            if (request?.IsValid() != true)
                throw new InvalidDataException("Invalid replay traction-switch input.");

            TractionSwitchAction release = TractionSwitchRequest.ButtonRelease(request.Action);
            ApplyReplayPowerInput(FindTractionSwitchTarget(request.Device), TractionSwitchEvent(request.Device, request.Action),
                release == TractionSwitchAction.None ? null : TractionSwitchEvent(request.Device, release));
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

        private bool TractionSwitchCheckpointIncomplete() => Simulator.PlayerLocomotive?.Train?.Cars.OfType<MSTSLocomotive>().Any(locomotive =>
            locomotive.LocomotivePowerSupply switch
            {
                ScriptedElectricPowerSupply electric => electric.TractionReplayCheckpointIncomplete,
                ScriptedDieselPowerSupply diesel => diesel.TractionReplayCheckpointIncomplete,
                _ => false,
            }) == true;

        public bool CanReplayTractionSwitchCheckpoint() => !ReplayHistory.Any(entry => entry is ReplayEntry<TractionSwitchRequest>)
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