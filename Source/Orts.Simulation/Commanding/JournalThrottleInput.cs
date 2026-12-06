using System;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    /// <summary>Passive standalone throttle percentage input.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalThrottleInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }

        /// <summary>Gets the requested analog percentage, before notch selection.</summary>
        public float Percent { get; }

        public JournalThrottleInput(double clockTime, float percent)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            if (!float.IsFinite(percent) || percent is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(percent));
            ClockTime = clockTime;
            Percent = percent;
        }
    }
}