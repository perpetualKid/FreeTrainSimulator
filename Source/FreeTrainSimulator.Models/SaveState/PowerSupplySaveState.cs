using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record PowerSupplySaveState
    {
        public CommandSwitchSaveState BatterySwitchState { get; init; }
        public CommandSwitchSaveState MasterKeyState { get; init; }
        public CommandSwitchSaveState ElectricTrainSupplySwitchState { get; init; }
        public bool FrontElectricTrainSupplyCableConnected { get; init; }
        public PowerSupplyState ElectricTrainSupplyState { get; init; }
        public PowerSupplyState LowVoltagePowerSupplyState { get; init; }
        public PowerSupplyState BatteryState { get; init; }
        public PowerSupplyState VentilationState { get; init; }
        public PowerSupplyState HeatingState { get; init; }
        public PowerSupplyState AirConditioningState { get; init; }
        public PowerSupplyState MainPowerSupplyState { get; init; }
        public PowerSupplyState AuxiliaryPowerSupplyState { get; init; }
        public PowerSupplyState CabPowerSupplyState { get; init; }
        public float HeatFlowRate { get; init; }
        public string ScriptName { get; init; }
        public CircuitBreakerSaveState CircuitBreakerState { get; init; }
        public CircuitBreakerSaveState TractionCutOffRelayState { get; init; }
    }
}
