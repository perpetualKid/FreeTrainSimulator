using System;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class EngineBrakeKeyInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock of the key edge.</summary>
        public double ClockTime { get; }

        /// <summary>Gets whether the edge belongs to the increase key.</summary>
        public bool Increase { get; }

        /// <summary>Gets whether the key was pressed rather than released.</summary>
        public bool Pressed { get; }

        public EngineBrakeKeyInput(double clockTime, bool increase, bool pressed)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            ClockTime = clockTime;
            Increase = increase;
            Pressed = pressed;
        }
    }
}