using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalThrottleValueInput : JournalInput
    {
        public float Value { get; }

        public override bool PayloadValid() => true;

        public JournalThrottleValueInput(double clockTime, float value) : base(clockTime)
        {
            if (!float.IsFinite(value) || value is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(value));
            Value = value;
        }
    }
}