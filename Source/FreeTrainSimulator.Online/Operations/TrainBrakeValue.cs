using System;

using MemoryPack;

namespace FreeTrainSimulator.Online.Operations
{
    /// <summary>Passive direct controller-value input, distinct from a continuous target ramp.</summary>
    [Serializable]
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class TrainBrakeValue
    {
        /// <summary>Gets the requested value before controller-specific clamping and notch selection.</summary>
        public float Value { get; init; }

        /// <summary>Creates input data without applying or recording an operation.</summary>
        public TrainBrakeValue(float value)
        {
            if (!float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            Value = value;
        }
    }
}