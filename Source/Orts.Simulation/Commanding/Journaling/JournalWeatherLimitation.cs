using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalWeatherLimitation : IJournalInput
    {
        public required double ClockTime { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime);
    }
}