using System;

using MemoryPack;

namespace FreeTrainSimulator.Online.Operations
{
    /// <summary>Passive target-ramp data; this is not a direct controller-value input.</summary>
    [Serializable]
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class TrainBrakeAdjustment
    {
        /// <summary>Gets whether the adjustment increases brake demand.</summary>
        public bool Increase { get; init; }

        /// <summary>Gets the completed target, or null for the existing no-target command semantics.</summary>
        public float? Target { get; init; }

        /// <summary>Creates adjustment data without applying or recording an operation.</summary>
        public TrainBrakeAdjustment(bool increase, float? target)
        {
            if (target.HasValue && !float.IsFinite(target.Value))
                throw new ArgumentOutOfRangeException(nameof(target));
            Increase = increase;
            Target = target;
        }
    }
}