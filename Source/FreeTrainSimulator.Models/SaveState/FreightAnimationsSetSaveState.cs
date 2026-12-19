using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record FreightAnimationsSetSaveState
    {
        public float FreightWeight { get; init; }
        public PickupType FreightType { get; init; }
        public ImmutableArray<FreightAnimationSaveState> FreightAnimations { get; init; }
        public ImmutableArray<FreightAnimationSaveState> EmptyAnimations { get; init; }
    }
}
