using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class CruiseControlSaveState : SaveStateBase
    {
        public float SelectetdSpeed { get; set; }
        public bool MaxForceDecreasing { get; set; }
        public bool MaxForceIncreasing { get; set; }
        public bool RestrictedRegionOdometerEnabled { get; set; }
        public double RestrictedRegionOdometerValue { get; set; }
        public float RestrictedRegionSelectedSpeed { get; set; }
        public float MaxAcceleration { get; set; }
        public int AxleNumber { get; set; }
        public bool DynamicBrakePriority { get; set; }
        public SpeedRegulatorMode SpeedRegulatorMode { get; set; }
        public SpeedSelectorMode SpeedSelectorMode { get; set; }
        public float TrainBrakePercent { get; set; }
        public int TrainLength { get; set; }
        public bool TrainBrakeActive { get; set; }
        public bool SelectedSpeedPresetPressed { get; set; }
        public bool ForceControlInitialized { get; set; }
        /// <summary>Elapsed native speed-selector time, including time between holds.</summary>
        public double SelectedSpeedClock { get; set; }
        /// <summary>Native speed-selector clock at the last repeated step.</summary>
        public double SelectedSpeedLastStep { get; set; }
        /// <summary>Raw non-percent force selector step; absent in older snapshots.</summary>
        public float? SelectedForceStep { get; set; }
        /// <summary>Signed automatic force integrator: throttle above zero, dynamic brake below zero.</summary>
        public double AutomaticForcePercent { get; set; }
        /// <summary>Previous automatic acceleration demand in meters per second squared.</summary>
        public float AutomaticAccelerationDemandMpSS { get; set; }
        /// <summary>Whether the automatic force breakout condition is latched.</summary>
        public bool AutomaticForceBreakout { get; set; }
        /// <summary>Accumulated automatic force reduction for wheel slip.</summary>
        public float AutomaticSlipReduction { get; set; }
        /// <summary>Elapsed launch power-reduction time after the locomotive started moving.</summary>
        public double LaunchReductionElapsedSeconds { get; set; }
        /// <summary>Whether launch power limiting is active.</summary>
        public bool LaunchPowerLimited { get; set; }



    }
}
