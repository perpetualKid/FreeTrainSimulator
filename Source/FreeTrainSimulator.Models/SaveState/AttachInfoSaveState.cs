using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record AttachInfoSaveState
    {
        public int TrainNumber { get; init; }
        public string TrainName { get; init; }
        public int StationPlatformReference { get; init; }
        public bool FirstToArrive { get; init; }
        public bool Reverse { get; init; }
        public bool Valid { get; init; }
        public bool ReadyToAttach { get; init; }
    }
}
