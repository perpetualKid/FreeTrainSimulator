using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CombinedAirBrakeInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        /// <summary>Gets the normalized cab handle request.</summary>
        public required float Value { get; init; }
        /// <summary>Gets the dividing position between the throttle and brake ranges.</summary>
        public required float SplitPosition { get; init; }
        /// <summary>Gets the request mapped to the selected controller.</summary>
        public required float ControlValue { get; init; }
        /// <summary>Gets whether the request selected the train brake rather than the throttle.</summary>
        public required bool TrainBrake { get; init; }
        /// <summary>Gets whether the locomotive was equipped with cruise control in Manual mode.</summary>
        public required bool ManualCruise { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Value is >= 0 and <= 1 && SplitPosition is > 0 and < 1 && ControlValue is >= 0 and <= 1;
    }
}