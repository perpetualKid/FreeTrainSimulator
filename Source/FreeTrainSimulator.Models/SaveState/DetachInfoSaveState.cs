using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DetachInfoSaveState
    {
        public int TrainNumber { get; init; }
        public string TrainName { get; init; }
        public DetachPositionInfo DetachPosition { get; init; }
        public int DetachSectionIndex { get; init; }
        public TransferUnits DetachUnits { get; init; }
        public int DetachUnitsNumber { get; init; }
        public int? DetachTime { get; init; }
        public bool? ReverseDetachedTrain { get; init; }
        public bool PlayerAutoDetach { get; init; }
        public ImmutableArray<string> DetachConsists { get; init; }
        public bool Valid { get; init; }
        public bool DetachFormedStatic { get; init; }
    }
}
