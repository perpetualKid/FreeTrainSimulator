using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record SteamLocomotiveSaveState
    {
        public bool RestoreGame { get; init; }
        public ControllerSaveState CutoffController { get; init; }
        public ControllerSaveState Injector1Controller { get; init; }
        public ControllerSaveState Injector2Controller { get; init; }
        public ControllerSaveState BlowerController { get; init; }
        public ControllerSaveState DamperController { get; init; }
        public ControllerSaveState FireboxDoorController { get; init; }
        public ControllerSaveState FiringRateController { get; init; }
        public ControllerSaveState SmallEjectorController { get; init; }
        public ControllerSaveState LargeEjectorController { get; init; }
        public double BoilerHeatOut { get; init; }
        public double BoilerHeatIn { get; init; }
        public double PreviousBoilerHeatOut { get; init; }
        public double PreviousBoilerHeatSmoothed { get; init; }
        public double BurnRate { get; init; }
        public double TenderCoalMass { get; init; }
        public double RestoredMaxTotalCombinedWaterVolume { get; init; }
        public double RestoredCombinedTenderWaterVolume { get; init; }
        public double CumulativeWaterConsumption { get; init; }
        public double CurrentAuxTenderWaterVolume { get; init; }
        public double CurrentLocoTenderWaterVolume { get; init; }
        public double PreviousTenderWaterVolume { get; init; }
        public bool SteamAuxTenderCoupled { get; init; }
        public double CylinderSteamUsage { get; init; }
        public double BoilerHeat { get; init; }
        public double BoilerMass { get; init; }
        public double BoilerPressure { get; init; }
        public bool CoalExhausted { get; init; }
        public bool WaterExhausted { get; init; }
        public bool FireExhausted { get; init; }
        public bool FuelBoost { get; init; }
        public double FuelBoostOnTimer { get; init; }
        public double FuelBoostResetTimer { get; init; }
        public bool FuelBoostReset { get; init; }
        public bool Injector1Active { get; init; }
        public double Injector1Fraction { get; init; }
        public bool Injector2Active { get; init; }
        public double Injector2Fraction { get; init; }
        public bool InjectorLockedOut { get; init; }
        public double InjectorLockOutTime { get; init; }
        public double InjectorLockOutResetTime { get; init; }
        public double WaterTempNew { get; init; }
        public double BkwDelta { get; init; }
        public double WaterFraction { get; init; }
        public double BoilerSteamHeat { get; init; }
        public double BoilerWaterHeat { get; init; }
        public double BoilerWaterDensity { get; init; }
        public double BoilerSteamDensity { get; init; }
        public double Evaporation { get; init; }
        public double FireMass { get; init; }
        public double FlueTemp { get; init; }
        public SteamGearPosition SteamGearPosition { get; init; }
        public double FuelBurnRateSmoothed { get; init; }
        public double BoilerHeatSmoothed { get; init; }
        public double FuelRateSmoothed { get; init; }
        public bool CylinderCocksOpen { get; init; }
        public bool CompoundBypassOpen { get; init; }
        public bool BlowdownValveOpen { get; init; }
        public bool ManualFiring { get; init; }
        public AiFiringOrder AiFiringOrder { get; init; }
        public bool AiFiringOverride { get; init; }
        public SteamGearingSaveState Gearing { get; init; }
        public double? BurnRateFilterValue { get; init; }
        public double? BoilerHeatFilterValue { get; init; }
        public double? FuelRateFilterValue { get; init; }
        public float CylinderCockHeatLoss { get; init; }
        public float SafetyValveHeatLoss { get; init; }
        public bool SafetyValveOpen { get; init; }
        public bool SafetyValve2Open { get; init; }
        public bool SafetyValve3Open { get; init; }
        public bool SafetyValve4Open { get; init; }
        public float PendingInjectorWaterDebit { get; init; }
        public float? HeatRatio { get; init; }
        public float? PressureRatio { get; init; }
        public float? FullBoilerHeatRatio { get; init; }
        public float? MaxBoilerHeatRatio { get; init; }
        public bool FusiblePlugBlown { get; init; }
        public float TotalSteamUsage { get; init; }
        public float PreviousTotalSteamUsage { get; init; }
        public bool FullBoilerHeat { get; init; }
        public bool FullMaxPressureBoilerHeat { get; init; }
        public bool ShovelAnyway { get; init; }
        public float? RadiationSteamLoss { get; init; }
        public float BlowerBurnEffect { get; init; }
        public float DamperBurnEffect { get; init; }
        public float BlowerSteamUsage { get; init; }
        public bool BlowerOn { get; init; }
        public bool? HotStart { get; init; }
        public double? SmokeColorFilterValue { get; init; }
        public float? TenderWaterControllerValue { get; init; }
    }
}
