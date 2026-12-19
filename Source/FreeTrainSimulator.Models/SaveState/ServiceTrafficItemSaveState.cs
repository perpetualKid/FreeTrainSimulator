using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Saved arrival, departure, and platform data for a service stop.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ServiceTrafficItemSaveState
    {
        public int ArrivalTime { get; init; }
        public int DepartureTime { get; init; }
        public float Distance { get; init; }
        public int PlatformId { get; init; }
    }
}
