using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record ExploreWeatherInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required ExploreWeatherState Weather { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Weather.Valid();
    }
}