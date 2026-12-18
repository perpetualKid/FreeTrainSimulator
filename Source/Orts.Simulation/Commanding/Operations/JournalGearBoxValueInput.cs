using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalGearBoxValueInput : JournalInput
    {
        public float Value { get; }

        public override bool PayloadValid() => true;

        public JournalGearBoxValueInput(double clockTime, float value) : base(clockTime)
        {
            if (!float.IsFinite(value) || value < 0)
                throw new ArgumentOutOfRangeException(nameof(value));
            Value = value;
        }
    }
}