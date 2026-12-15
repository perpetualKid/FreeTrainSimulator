using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record PlayerPowerRequest
    {
        public required PlayerPowerAction Action { get; init; }

        internal bool PayloadValid() => Action != PlayerPowerAction.None && Enum.IsDefined(Action);

        internal PowerSupplyEvent Event => Action switch
        {
            PlayerPowerAction.CloseBatterySwitch => PowerSupplyEvent.CloseBatterySwitch,
            PlayerPowerAction.OpenBatterySwitch => PowerSupplyEvent.OpenBatterySwitch,
            PlayerPowerAction.PressBatteryClose => PowerSupplyEvent.CloseBatterySwitchButtonPressed,
            PlayerPowerAction.ReleaseBatteryClose => PowerSupplyEvent.CloseBatterySwitchButtonReleased,
            PlayerPowerAction.PressBatteryOpen => PowerSupplyEvent.OpenBatterySwitchButtonPressed,
            PlayerPowerAction.ReleaseBatteryOpen => PowerSupplyEvent.OpenBatterySwitchButtonReleased,
            PlayerPowerAction.PressServiceRetention => PowerSupplyEvent.ServiceRetentionButtonPressed,
            PlayerPowerAction.ReleaseServiceRetention => PowerSupplyEvent.ServiceRetentionButtonReleased,
            PlayerPowerAction.PressServiceRetentionCancellation => PowerSupplyEvent.ServiceRetentionCancellationButtonPressed,
            PlayerPowerAction.ReleaseServiceRetentionCancellation => PowerSupplyEvent.ServiceRetentionCancellationButtonReleased,
            PlayerPowerAction.ToggleDieselEngine => PowerSupplyEvent.TogglePlayerEngine,
            PlayerPowerAction.SwitchOnElectricTrainSupply => PowerSupplyEvent.SwitchOnElectricTrainSupply,
            PlayerPowerAction.SwitchOffElectricTrainSupply => PowerSupplyEvent.SwitchOffElectricTrainSupply,
            PlayerPowerAction.ToggleHelperEngines => PowerSupplyEvent.ToggleHelperEngine,
            _ => throw new ArgumentOutOfRangeException(nameof(Action)),
        };

        internal PlayerPowerAction ButtonRelease => Action switch
        {
            PlayerPowerAction.PressBatteryClose or PlayerPowerAction.ReleaseBatteryClose => PlayerPowerAction.ReleaseBatteryClose,
            PlayerPowerAction.PressBatteryOpen or PlayerPowerAction.ReleaseBatteryOpen => PlayerPowerAction.ReleaseBatteryOpen,
            PlayerPowerAction.PressServiceRetention or PlayerPowerAction.ReleaseServiceRetention => PlayerPowerAction.ReleaseServiceRetention,
            PlayerPowerAction.PressServiceRetentionCancellation or PlayerPowerAction.ReleaseServiceRetentionCancellation => PlayerPowerAction.ReleaseServiceRetentionCancellation,
            _ => PlayerPowerAction.None,
        };
    }
}