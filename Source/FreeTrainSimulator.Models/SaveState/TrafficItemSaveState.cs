using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Saved efficiency and platform assignment for an AI traffic item.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrafficItemSaveState
    {
        public float Efficiency { get; init; }
        public int PlatformStartId { get; init; }
    }
}
