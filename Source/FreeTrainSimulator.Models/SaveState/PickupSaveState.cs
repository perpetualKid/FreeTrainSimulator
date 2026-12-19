using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record PickupSaveState
    {
        public bool PickupStaticConsist { get; init; }
        public int TrainNumber { get; init; }
        public string TrainName { get; init; }
        public int StationPlatformReference { get; init; }
        public bool Valid { get; init; }

    }
}
