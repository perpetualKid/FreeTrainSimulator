using System;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common;
using Orts.Simulation.Commanding.Journaling;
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
            if (!request.PayloadValid())
                throw new ArgumentOutOfRangeException(nameof(action), request, "Invalid traction-switch input.");
            if (precedingOrder is not (TractionSwitchAction.None or TractionSwitchAction.CloseOrder or TractionSwitchAction.OpenOrder))
                throw new ArgumentOutOfRangeException(nameof(precedingOrder));

            TractionSwitchAction release = TractionSwitchRequest.ButtonRelease(action);
            ApplyLivePowerInput(FindTractionSwitchTarget(device), TractionSwitchEvent(device, action),
                release == TractionSwitchAction.None ? null : TractionSwitchEvent(device, release), fromCab ? PowerInputSource.Cab : PowerInputSource.Keyboard, beforeApply, target =>
            {
                if (precedingOrder != TractionSwitchAction.None)
                    ApplyAndRecord(new TractionSwitchRequest { Device = device, Action = precedingOrder });
                ApplyAndRecord(request);

                void ApplyAndRecord(TractionSwitchRequest applied)
                {
                    MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
                    double clock = Simulator.ClockTime;
                    bool supported = PeriodicCommandJournalAcceptingInputs && CanJournalTractionSwitch(locomotive, target, device);
                    bool valid = double.IsFinite(clock);
                    CapturePeriodicCabInput(locomotive, supported, valid,
                        supported && valid ? new TractionSwitchInput(clock) { Request = applied } : null, applied.Action.ToString());
                    target.HandleEvent(TractionSwitchEvent(device, applied.Action));
                    RecordAppliedReplayEntry(new ReplayEntry<TractionSwitchRequest>(clock, applied));
                }
            }, captureInHandler: true);
        }

        private bool CanJournalTractionSwitch(MSTSLocomotive locomotive, ILocomotivePowerSupply target, TractionSwitchDevice device) =>
            device == TractionSwitchDevice.TractionCutOffRelay && IsOriginalExploreLocomotive(locomotive)
            && locomotive.Train.Cars.Count == 1 && ReferenceEquals(locomotive.LocomotivePowerSupply, target)
            && locomotive.TrainControlSystem.BuiltInVigilance && target is ScriptedDieselPowerSupply diesel
            && diesel.JournalPowerRequestsSupported && diesel.TractionCutOffRelay?.UsesBuiltInManualRelay == true;

        private static ScriptedTractionCutOffRelay GetJournalDieselRelay(MSTSLocomotive locomotive) =>
            locomotive?.Train?.Cars.Count == 1 && locomotive.TrainControlSystem.BuiltInVigilance
            && !locomotive.TrainControlSystem.HasOverspeedMonitor
            && locomotive.LocomotivePowerSupply is ScriptedDieselPowerSupply diesel && diesel.JournalPowerRequestsSupported
                ? diesel.TractionCutOffRelay : null;

        private static void RequireRestorableDieselRelayTiming(MSTSLocomotive locomotive)
        {
            ScriptedTractionCutOffRelay journalRelay = GetJournalDieselRelay(locomotive);
            foreach (TrainCar car in locomotive.Train.Cars)
            {
                if (car is not MSTSDieselLocomotive diesel || diesel.LocomotivePowerSupply is not ScriptedDieselPowerSupply supply
                    || supply.TractionCutOffRelay?.HasActiveBuiltInClosingTimer != true)
                    continue;

                ScriptedTractionCutOffRelay relay = supply.TractionCutOffRelay;
                if (!ReferenceEquals(relay, journalRelay) || !relay.UsesBuiltInAutomaticRelay)
                    throw new InvalidOperationException("A journal baseline requires a settled traction cut-off relay for this consist or train control system.");
                double? remaining = relay.CaptureJournalTiming().ClosingTimeRemaining;
                if (!remaining.HasValue || !double.IsFinite(remaining.Value) || relay.State != TractionCutOffRelayState.Closing)
                    throw new InvalidOperationException("A journal baseline requires a valid diesel relay closing deadline.");
            }
        }

        private void ApplyJournalTractionSwitch(TractionSwitchRequest request)
        {
            MSTSLocomotive locomotive = journalPlayback.ResolveController(Simulator);
            if (!CanJournalTractionSwitch(locomotive, FindTractionSwitchTarget(request.Device), request.Device))
                throw new InvalidDataException("Journal traction switch request does not match the supported player power supply and relay.");
            ApplyReplayTractionSwitch(request);
        }

        private void ApplyReplayTractionSwitch(TractionSwitchRequest request)
        {
            if (request?.PayloadValid() != true)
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