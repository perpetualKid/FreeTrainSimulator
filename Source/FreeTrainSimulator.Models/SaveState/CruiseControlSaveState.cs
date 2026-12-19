using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CruiseControlSaveState
    {
        public float SelectetdSpeed { get; init; }
        public bool MaxForceDecreasing { get; init; }
        public bool MaxForceIncreasing { get; init; }
        public bool RestrictedRegionOdometerEnabled { get; init; }
        public double RestrictedRegionOdometerValue { get; init; }
        public float RestrictedRegionSelectedSpeed { get; init; }
        public float MaxAcceleration { get; init; }
        public int AxleNumber { get; init; }
        public bool DynamicBrakePriority { get; init; }
        public SpeedRegulatorMode SpeedRegulatorMode { get; init; }
        public SpeedSelectorMode SpeedSelectorMode { get; init; }
        public float TrainBrakePercent { get; init; }
        public int TrainLength { get; init; }
        public bool TrainBrakeActive { get; init; }
        public bool SelectedSpeedPresetPressed { get; init; }
        public bool ForceControlInitialized { get; init; }
        /// <summary>Elapsed native speed-selector time, including time between holds.</summary>
        public double SelectedSpeedClock { get; init; }
        /// <summary>Native speed-selector clock at the last repeated step.</summary>
        public double SelectedSpeedLastStep { get; init; }
        /// <summary>Raw non-percent force selector step; absent in older snapshots.</summary>
        public float? SelectedForceStep { get; init; }
        /// <summary>Signed automatic force integrator: throttle above zero, dynamic brake below zero.</summary>
        public double AutomaticForcePercent { get; init; }
        /// <summary>Previous automatic acceleration demand in meters per second squared.</summary>
        public float AutomaticAccelerationDemandMpSS { get; init; }
        /// <summary>Whether the automatic force breakout condition is latched.</summary>
        public bool AutomaticForceBreakout { get; init; }
        /// <summary>Accumulated automatic force reduction for wheel slip.</summary>
        public float AutomaticSlipReduction { get; init; }
        /// <summary>Elapsed launch power-reduction time after the locomotive started moving.</summary>
        public double LaunchReductionElapsedSeconds { get; init; }
        /// <summary>Whether launch power limiting is active.</summary>
        public bool LaunchPowerLimited { get; init; }

    }
}
