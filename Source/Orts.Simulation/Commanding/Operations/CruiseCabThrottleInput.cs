using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record CruiseCabThrottleInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        /// <summary>Gets the requested cab handle position, or null for a cruise transition alone.</summary>
        public required float? Value { get; init; }
        public required bool CombinedHandle { get; init; }
        /// <summary>Gets the preceding speed selection for an Auto-to-Manual transition, or null for Manual input.</summary>
        public required float? AutoSelectedSpeedMpS { get; init; }
        public required float? ThrottleValue { get; init; }
        public required bool ClearSelectedSpeed { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && (Value.HasValue || AutoSelectedSpeedMpS.HasValue)
            && Value.HasValue == ThrottleValue.HasValue && (!Value.HasValue || Value is >= 0 and <= 1 && ThrottleValue is >= 0 and <= 1)
            && (!ClearSelectedSpeed || AutoSelectedSpeedMpS.HasValue)
            && (!AutoSelectedSpeedMpS.HasValue || float.IsFinite(AutoSelectedSpeedMpS.Value) && AutoSelectedSpeedMpS.Value >= 0);
    }
}