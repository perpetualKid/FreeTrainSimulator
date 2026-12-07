using System;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ThrottleKeyInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock of the key edge.</summary>
        public double ClockTime { get; }

        /// <summary>Gets whether this is the increase key.</summary>
        public bool Increase { get; }

        /// <summary>Gets whether this is a press rather than a release.</summary>
        public bool Pressed { get; }

        public ThrottleKeyInput(double clockTime, bool increase, bool pressed)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            ClockTime = clockTime;
            Increase = increase;
            Pressed = pressed;
        }
    }
}