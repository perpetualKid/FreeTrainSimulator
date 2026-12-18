using System;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CruiseControlInput : IJournalInput
    {
        /// <summary>Simulation clock at the native edge.</summary>
        public required double ClockTime { get; init; }
        /// <summary>Native action, not the value reached after holding the key.</summary>
        public required CruiseControlAction Action { get; init; }
        /// <summary>Regulator mode before the edge.</summary>
        public required SpeedRegulatorMode RegulatorMode { get; init; }
        /// <summary>Selector mode before the edge.</summary>
        public required SpeedSelectorMode SelectorMode { get; init; }
        /// <summary>Selected speed before the edge, in meters per second.</summary>
        public required float SelectedSpeedMpS { get; init; }
        /// <summary>Selected maximum force before the edge, in percent.</summary>
        public required float SelectedForcePercent { get; init; }
        /// <summary>Regulator mode resolved by the native configuration.</summary>
        public required SpeedRegulatorMode ResultRegulatorMode { get; init; }
        /// <summary>Selector mode resolved by the native configuration.</summary>
        public required SpeedSelectorMode ResultSelectorMode { get; init; }
        /// <summary>Prior force hold for a throttle-key edge; null for a dedicated cruise control.</summary>
        public bool? ThrottleForceHeldBefore { get; init; }
        /// <summary>Prior native throttle position; present only for speed-selector throttle keys.</summary>
        public float? ThrottleSpeedHandleBefore { get; init; }
        public bool? ThrottleSpeedHeldBefore { get; init; }

        internal static bool IsForceKeyAction(CruiseControlAction action) => action is CruiseControlAction.IncreaseForcePressed
            or CruiseControlAction.IncreaseForceReleased or CruiseControlAction.DecreaseForcePressed or CruiseControlAction.DecreaseForceReleased;

        public bool PayloadValid() => double.IsFinite(ClockTime) && Enum.IsDefined(Action)
            && RegulatorMode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto
            && ResultRegulatorMode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto
            && Enum.IsDefined(SelectorMode) && Enum.IsDefined(ResultSelectorMode)
            && float.IsFinite(SelectedSpeedMpS) && SelectedSpeedMpS >= 0
            && float.IsFinite(SelectedForcePercent) && SelectedForcePercent >= 0
            && (!ThrottleForceHeldBefore.HasValue || IsForceKeyAction(Action) && RegulatorMode == SpeedRegulatorMode.Auto
                && ResultRegulatorMode == RegulatorMode && SelectorMode == SpeedSelectorMode.Neutral && ResultSelectorMode == SelectorMode
                && SelectedSpeedMpS == 0 && SelectedForcePercent <= 100)
            && (!(ThrottleSpeedHandleBefore.HasValue || ThrottleSpeedHeldBefore.HasValue)
                || !ThrottleForceHeldBefore.HasValue && ThrottleSpeedHandleBefore is >= 0 and <= 1 && ThrottleSpeedHeldBefore.HasValue
                && Action is (CruiseControlAction.IncreaseSpeedPressed or CruiseControlAction.IncreaseSpeedReleased
                    or CruiseControlAction.DecreaseSpeedPressed or CruiseControlAction.DecreaseSpeedReleased)
                && RegulatorMode == SpeedRegulatorMode.Auto && ResultRegulatorMode == RegulatorMode
                && SelectorMode == SpeedSelectorMode.Neutral && ResultSelectorMode == SelectorMode && SelectedForcePercent == 0);
    }
}