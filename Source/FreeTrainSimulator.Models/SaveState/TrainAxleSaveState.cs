using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrainAxleSaveState
    {
        public float SlipPercentage { get; init; }
        public float SlipSpeed { get; init; }
        public float AxleForce { get; init; }
    }
}
