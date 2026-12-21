using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalCommandLimitation : IJournalInput
    {
        /// <summary>Simulation clock at the first unsupported command in this segment.</summary>
        public required double ClockTime { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime);
    }
}