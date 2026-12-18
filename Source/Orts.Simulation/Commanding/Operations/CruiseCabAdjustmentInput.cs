using System;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CruiseCabAdjustmentInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required bool Force { get; init; }
        public required bool Metric { get; init; }
        public required float Movement { get; init; }
        public required float Scale { get; init; }
        public required SpeedRegulatorMode RegulatorMode { get; init; }
        public required float PreviousValue { get; init; }
        public required float ResultValue { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && float.IsFinite(Movement) && Movement != 0
            && float.IsFinite(Scale) && Scale >= 0 && float.IsFinite(Movement * Scale)
            && RegulatorMode is SpeedRegulatorMode.Manual or SpeedRegulatorMode.Auto
            && float.IsFinite(PreviousValue) && PreviousValue >= 0 && float.IsFinite(ResultValue) && ResultValue >= 0 && ResultValue != PreviousValue;
    }
}
