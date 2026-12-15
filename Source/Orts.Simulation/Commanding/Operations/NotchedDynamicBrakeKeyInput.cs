using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record NotchedDynamicBrakeKeyInput : IJournalInput
    {
        /// <summary>Gets the simulation clock at the key edge.</summary>
        public required double ClockTime { get; init; }

        /// <summary>Gets whether the edge belongs to the increase key.</summary>
        public required bool Increase { get; init; }

        /// <summary>Gets whether the key was pressed rather than released.</summary>
        public required bool Pressed { get; init; }

        /// <summary>Gets the native engagement delay in seconds.</summary>
        public required float EngagementDelay { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && float.IsFinite(EngagementDelay) && EngagementDelay >= 0;
    }
}