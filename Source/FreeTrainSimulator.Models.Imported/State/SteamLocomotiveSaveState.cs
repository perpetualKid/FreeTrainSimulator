using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class SteamLocomotiveSaveState : SaveStateBase
    {
        public bool RestoreGame { get; set; }
        public ControllerSaveState CutoffController { get; set; }
        public ControllerSaveState Injector1Controller { get; set; }
        public ControllerSaveState Injector2Controller { get; set; }
        public ControllerSaveState BlowerController { get; set; }
        public ControllerSaveState DamperController { get; set; }
        public ControllerSaveState FireboxDoorController { get; set; }
        public ControllerSaveState FiringRateController { get; set; }
        public ControllerSaveState SmallEjectorController { get; set; }
        public ControllerSaveState LargeEjectorController { get; set; }
        public double BoilerHeatOut { get; set; }
        public double BoilerHeatIn { get; set; }
        public double PreviousBoilerHeatOut { get; set; }
        public double PreviousBoilerHeatSmoothed { get; set; }
        public double BurnRate { get; set; }
        public double TenderCoalMass { get; set; }
        public double RestoredMaxTotalCombinedWaterVolume { get; set; }
        public double RestoredCombinedTenderWaterVolume { get; set; }
        public double CumulativeWaterConsumption { get; set; }
        public double CurrentAuxTenderWaterVolume { get; set; }
        public double CurrentLocoTenderWaterVolume { get; set; }
        public double PreviousTenderWaterVolume { get; set; }
        public bool SteamAuxTenderCoupled { get; set; }
        public double CylinderSteamUsage { get; set; }
        public double BoilerHeat { get; set; }
        public double BoilerMass { get; set; }
        public double BoilerPressure { get; set; }
        public bool CoalExhausted { get; set; }
        public bool WaterExhausted { get; set; }
        public bool FireExhausted { get; set; }
        public bool FuelBoost { get; set; }
        public double FuelBoostOnTimer { get; set; }
        public double FuelBoostResetTimer { get; set; }
        public bool FuelBoostReset { get; set; }
        public bool Injector1Active { get; set; }
        public double Injector1Fraction { get; set; }
        public bool Injector2Active { get; set; }
        public double Injector2Fraction { get; set; }
        public bool InjectorLockedOut { get; set; }
        public double InjectorLockOutTime { get; set; }
        public double InjectorLockOutResetTime { get; set; }
        public double WaterTempNew { get; set; }
        public double BkwDelta { get; set; }
        public double WaterFraction { get; set; }
        public double BoilerSteamHeat { get; set; }
        public double BoilerWaterHeat { get; set; }
        public double BoilerWaterDensity { get; set; }
        public double BoilerSteamDensity { get; set; }
        public double Evaporation { get; set; }
        public double FireMass { get; set; }
        public double FlueTemp { get; set; }
        public SteamGearPosition SteamGearPosition { get; set; }
        public double FuelBurnRateSmoothed { get; set; }
        public double BoilerHeatSmoothed { get; set; }
        public double FuelRateSmoothed { get; set; }
        public bool CylinderCocksOpen { get; set; }
        public bool CompoundBypassOpen { get; set; }
        public bool BlowdownValveOpen { get; set; }
        public bool ManualFiring { get; set; }
        public AiFiringOrder AiFiringOrder { get; set; }
        public bool AiFiringOverride { get; set; }
        public SteamGearingSaveState Gearing { get; set; }
        public double? BurnRateFilterValue { get; set; }
        public double? BoilerHeatFilterValue { get; set; }
        public double? FuelRateFilterValue { get; set; }
        public float CylinderCockHeatLoss { get; set; }
        public float SafetyValveHeatLoss { get; set; }
        public bool SafetyValveOpen { get; set; }
        public bool SafetyValve2Open { get; set; }
        public bool SafetyValve3Open { get; set; }
        public bool SafetyValve4Open { get; set; }
        public float PendingInjectorWaterDebit { get; set; }
        public float? HeatRatio { get; set; }
        public float? PressureRatio { get; set; }
        public float? FullBoilerHeatRatio { get; set; }
        public float? MaxBoilerHeatRatio { get; set; }
        public bool FusiblePlugBlown { get; set; }
        public float TotalSteamUsage { get; set; }
        public float PreviousTotalSteamUsage { get; set; }
        public bool FullBoilerHeat { get; set; }
        public bool FullMaxPressureBoilerHeat { get; set; }
        public bool ShovelAnyway { get; set; }
        public float? RadiationSteamLoss { get; set; }
        public float BlowerBurnEffect { get; set; }
        public float DamperBurnEffect { get; set; }
        public float BlowerSteamUsage { get; set; }
        public bool BlowerOn { get; set; }
        public bool? HotStart { get; set; }
        public double? SmokeColorFilterValue { get; set; }
        public float? TenderWaterControllerValue { get; set; }
    }
}
