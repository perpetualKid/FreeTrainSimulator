using System;

using MemoryPack;

using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Analog throttle input in a manual origin replay.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReplayThrottlePercentInput : IReplayEntry
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }

        /// <summary>Gets the requested percentage before notch selection.</summary>
        public float Percent { get; }

        public ReplayThrottlePercentInput(double clockTime, float percent)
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