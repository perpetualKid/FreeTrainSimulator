using System;
using System.Collections.Generic;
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
        private enum PowerInputSource { Keyboard, Cab, ElectricCancellationKey }

        private readonly Dictionary<PowerSupplyEvent, (ILocomotivePowerSupply Target, PowerInputSource Source)> livePowerButtons = new Dictionary<PowerSupplyEvent, (ILocomotivePowerSupply Target, PowerInputSource Source)>();
        private readonly Dictionary<PowerSupplyEvent, ILocomotivePowerSupply> replayPowerButtons = new Dictionary<PowerSupplyEvent, ILocomotivePowerSupply>();

        public void SetKeyboardPlayerPower(PlayerPowerAction action, Action beforeApply) => SetPlayerPower(action, PowerInputSource.Keyboard, beforeApply);

        public void SetCabPlayerPower(PlayerPowerAction action, Action beforeApply) => SetPlayerPower(action, PowerInputSource.Cab, beforeApply);

        public void SetElectricRetentionCancellationKey(bool pressed, Action beforeApply) => SetPlayerPower(
            pressed ? PlayerPowerAction.PressServiceRetention : PlayerPowerAction.ReleaseServiceRetention, PowerInputSource.ElectricCancellationKey, beforeApply);

        private void SetPlayerPower(PlayerPowerAction action, PowerInputSource source, Action beforeApply)
        {
            PlayerPowerRequest request = new PlayerPowerRequest() { Action = action };
            if (!request.IsValid())
                throw new ArgumentOutOfRangeException(nameof(action));

            ApplyLivePowerInput(FindPlayerPowerTarget(action), request.Event, GetButtonRelease(request), source, beforeApply, target =>
            {
                ApplyAndRecord(request);
                // The close key sends the button edge first; scripts can change the switch before the toggle is read.
                if (source == PowerInputSource.Keyboard && action == PlayerPowerAction.PressBatteryClose)
                    ApplyAndRecord(new PlayerPowerRequest { Action = target.BatterySwitch.CommandSwitch ? PlayerPowerAction.OpenBatterySwitch : PlayerPowerAction.CloseBatterySwitch });

                void ApplyAndRecord(PlayerPowerRequest applied)
                {
                    target.HandleEvent(applied.Event);
                    RecordAppliedReplayEntry(new ReplayEntry<PlayerPowerRequest>(Simulator.ClockTime, applied));
                }
            });
        }

        private void ApplyReplayPlayerPower(PlayerPowerRequest request)
        {
            if (request?.IsValid() != true)
                throw new InvalidDataException("Invalid replay player power input.");
            ApplyReplayPowerInput(FindPlayerPowerTarget(request.Action), request.Event, GetButtonRelease(request));
        }

        private ILocomotivePowerSupply FindPlayerPowerTarget(PlayerPowerAction action)
        {
            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            if (action == PlayerPowerAction.ToggleDieselEngine && locomotive is not MSTSDieselLocomotive)
                return null;

            ILocomotivePowerSupply target = locomotive?.LocomotivePowerSupply;
            
            if (action is PlayerPowerAction.SwitchOnElectricTrainSupply or PlayerPowerAction.SwitchOffElectricTrainSupply)
                return target?.ElectricTrainSupplySwitch != null ? target : null;
            return (action is >= PlayerPowerAction.CloseBatterySwitch and <= PlayerPowerAction.ReleaseBatteryOpen) && target?.BatterySwitch == null
                ? null : target;
        }

        private static PowerSupplyEvent? GetButtonRelease(PlayerPowerRequest request) => request.ButtonRelease == PlayerPowerAction.None
            ? null : new PlayerPowerRequest { Action = request.ButtonRelease }.Event;

        private void ApplyLivePowerInput(ILocomotivePowerSupply target, PowerSupplyEvent input, PowerSupplyEvent? release, PowerInputSource source, Action beforeApply, Action<ILocomotivePowerSupply> applyAndRecord)
        {
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (input == release)
            {
                if (!livePowerButtons.TryGetValue(release.Value, out var owner) || owner.Source != source)
                    return;
                target = owner.Target;
            }
            else if (target == null || release.HasValue && livePowerButtons.ContainsKey(release.Value))
                return;

            beforeApply();
            PrepareManualOnlyInput(nameof(ApplyLivePowerInput));
            applyAndRecord(target);
            if (input == release)
                livePowerButtons.Remove(release.Value);
            else if (release.HasValue)
                livePowerButtons.Add(release.Value, (target, source));
        }

        private void ApplyReplayPowerInput(ILocomotivePowerSupply target, PowerSupplyEvent input, PowerSupplyEvent? release)
        {
            if (input == release)
            {
                if (!replayPowerButtons.TryGetValue(release.Value, out target))
                    throw new InvalidDataException("Replay released a power-supply button that was not held.");
            }
            else if (target == null || release.HasValue && replayPowerButtons.ContainsKey(release.Value))
                throw new InvalidDataException("Replay power input has no matching receiver or the button is already held.");

            target.HandleEvent(input);
            if (input == release)
                replayPowerButtons.Remove(release.Value);
            else if (release.HasValue)
                replayPowerButtons.Add(release.Value, target);
        }

        private void InterruptReplayPowerButtons()
        {
            if (replayPowerButtons.Count == 0)
                return;

            foreach (var button in replayPowerButtons)
                button.Value.HandleEvent(button.Key);
            replayPowerButtons.Clear();
            MarkManualHistoryIncomplete();
        }

        public void ReleaseLivePowerButtons(ILocomotivePowerSupply target)
        {
            ArgumentNullException.ThrowIfNull(target);

            if (livePowerButtons.Count == 0)
                return;

            foreach (PowerSupplyEvent release in livePowerButtons.Where(button => ReferenceEquals(button.Value.Target, target)).Select(button => button.Key).ToArray())
            {
                MarkReplayHistoryUnavailable();
                target.HandleEvent(release);
                livePowerButtons.Remove(release);
            }
        }

        public void ReleaseRestoredPlayerBatteryButtons()
        {
            ILocomotivePowerSupply target = Simulator.PlayerLocomotive?.LocomotivePowerSupply;
            BatterySwitch battery = target?.BatterySwitch;
            if (battery == null || (!battery.CommandButtonOn && !battery.CommandButtonOff))
                return;

            MarkReplayHistoryUnavailable();
            if (battery.CommandButtonOn)
                target.HandleEvent(PowerSupplyEvent.CloseBatterySwitchButtonReleased);
            if (battery.CommandButtonOff)
                target.HandleEvent(PowerSupplyEvent.OpenBatterySwitchButtonReleased);
        }
    }
}