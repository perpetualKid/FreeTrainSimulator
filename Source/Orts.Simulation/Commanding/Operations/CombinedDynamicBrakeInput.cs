using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CombinedDynamicBrakeInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required float Value { get; init; }
        public required float SplitPosition { get; init; }
        public required float Delay { get; init; }
        public required float MappedValue { get; init; }
        public required CombinedDynamicBrakeAction Action { get; init; }
        public required float PriorBrakeValue { get; init; }
        public required float PriorBrakeIntermediateValue { get; init; }
        public required float PriorBrakePercent { get; init; }
        public required float PriorThrottle { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Value is >= 0 and <= 1 && SplitPosition is > 0 and < 1
            && float.IsFinite(Delay) && Delay >= 0 && MappedValue is >= 0 and <= 1 && PriorBrakeValue is >= 0 and <= 1
            && PriorBrakeIntermediateValue is >= 0 and <= 1
            && PriorBrakePercent is >= -1 and <= 100 && PriorThrottle is >= 0 and <= 1
            && Action is >= CombinedDynamicBrakeAction.Throttle and <= CombinedDynamicBrakeAction.Disengage;
    }
}
