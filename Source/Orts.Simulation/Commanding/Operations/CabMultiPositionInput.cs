using System;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CabMultiPositionInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required int ControllerId { get; init; }
        public required float Step { get; init; }
        public required bool Dragging { get; init; }
        public required CruiseControllerPosition DetentBefore { get; init; }
        public required bool ArmedBefore { get; init; }
        public required SpeedRegulatorMode RegulatorBefore { get; init; }
        public required SpeedSelectorMode SelectorBefore { get; init; }
        public required bool ImmediateIncreaseReturn { get; init; }
        public required bool ImmediateDecreaseReturn { get; init; }
        public required bool SelectsOnAtIncrease { get; init; }
        public float? ManualThrottleBefore { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Step is -1 or 0 or 1
            && DetentBefore is CruiseControllerPosition.Neutral or CruiseControllerPosition.ThrottleIncrease or CruiseControllerPosition.ThrottleDecrease
            && RegulatorBefore is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto && Enum.IsDefined(SelectorBefore)
            // The native smooth controller can briefly overshoot its nominal range on an MPC update.
            && (!ManualThrottleBefore.HasValue || (RegulatorBefore == SpeedRegulatorMode.Manual && float.IsFinite(ManualThrottleBefore.Value)))
            && !(Step == 0 && Dragging && ArmedBefore);
    }
}