using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TransferInfoSaveState
    {
        public TransferType TransferType { get; init; }
        public TransferUnits TransferUnits { get; init; }
        public int TransferUnitsCount { get; init; }
        public ImmutableArray<string> TransferConsists { get; init; }
        public int TrainNumber { get; init; }
        public string TrainName { get; init; }
        public int StationPlatformReference { get; init; }
        public bool Valid { get; init; }
    }
}
