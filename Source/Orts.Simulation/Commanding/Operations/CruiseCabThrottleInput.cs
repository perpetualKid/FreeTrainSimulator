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
        public float? SelectorSpeedBeforeMpS { get; init; }
        public float? SelectorSpeedAfterMpS { get; init; }
        public float? SelectorForceBeforePercent { get; init; }
        public float? SelectorHandleBefore { get; init; }
        public bool? SelectorMovesThrottle { get; init; }

        public bool PayloadValid()
        {
            if (!double.IsFinite(ClockTime))
                return false;
            bool speedSelector = SelectorSpeedBeforeMpS.HasValue || SelectorSpeedAfterMpS.HasValue;
            bool forceSelector = SelectorForceBeforePercent.HasValue || SelectorHandleBefore.HasValue || SelectorMovesThrottle.HasValue;
            if (speedSelector || forceSelector)
                return !CombinedHandle && Value is >= 0 and <= 1 && !ThrottleValue.HasValue && !AutoSelectedSpeedMpS.HasValue && !ClearSelectedSpeed
                    && (speedSelector ? !forceSelector && ValidSpeed(SelectorSpeedBeforeMpS) && ValidSpeed(SelectorSpeedAfterMpS)
                        : SelectorForceBeforePercent is >= 0 and <= 100 && SelectorHandleBefore is >= 0 and <= 1
                            && SelectorHandleBefore != Value && SelectorMovesThrottle.HasValue);

            return (Value.HasValue || AutoSelectedSpeedMpS.HasValue) && Value.HasValue == ThrottleValue.HasValue
                && (!Value.HasValue || Value is >= 0 and <= 1 && ThrottleValue is >= 0 and <= 1)
                && (!ClearSelectedSpeed || AutoSelectedSpeedMpS.HasValue)
                && (!AutoSelectedSpeedMpS.HasValue || ValidSpeed(AutoSelectedSpeedMpS));
        }

        private static bool ValidSpeed(float? speed) => speed.HasValue && float.IsFinite(speed.Value) && speed.Value >= 0;
    }
}