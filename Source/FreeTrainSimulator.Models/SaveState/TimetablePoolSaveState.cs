using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TimetablePoolSaveState
    {
        public TimetablePoolType PoolType { get; init; }
        public string PoolName { get; init; }
        public bool ForceCreation { get; init; }
        public ImmutableArray<TimetablePoolDetailSaveState> PoolDetails { get; init; }
        public ImmutableArray<AccessPathDetailSaveState> AccessDetails { get; init; }
        public int TurntableIndex { get; init; }
        public float TurntableApproachClearance { get; init; }
        public float TurntableReleaseClearance { get; init; }
        public float? TurntableSpeed { get; init; }
        public int? TurntableFrameRate { get; init; }

    }
}

