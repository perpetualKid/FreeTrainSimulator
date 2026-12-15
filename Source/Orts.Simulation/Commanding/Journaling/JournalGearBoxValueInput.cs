using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalGearBoxValueInput : JournalInput
    {
        public float Value { get; }

        public JournalGearBoxValueInput(double clockTime, float value) : base(clockTime)
        {
            if (!float.IsFinite(value) || value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            Value = value;
        }
    }
}