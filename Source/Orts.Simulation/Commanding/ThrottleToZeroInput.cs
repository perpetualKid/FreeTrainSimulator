using System;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ThrottleToZeroInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock at which the throttle starts moving to zero.</summary>
        public double ClockTime { get; }

        public ThrottleToZeroInput(double clockTime)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            ClockTime = clockTime;
        }
    }
}
