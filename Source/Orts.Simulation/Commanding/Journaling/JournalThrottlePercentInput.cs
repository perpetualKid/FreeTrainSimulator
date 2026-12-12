using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Passive standalone throttle percentage input.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalThrottlePercentInput : JournalInput
    {
        /// <summary>Gets the requested analog percentage, before notch selection.</summary>
        public float Percent { get; }

        public JournalThrottlePercentInput(double clockTime, float percent) : base(clockTime)
        {
            if (!float.IsFinite(percent) || percent is < 0 or > 100)
                throw new ArgumentOutOfRangeException(nameof(percent));
            Percent = percent;
        }
    }
}