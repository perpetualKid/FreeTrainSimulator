using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>A train position within a track circuit and its route.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitPositionSaveState
    {
        public int TrackCircuitSectionIndex { get; init; }
        public TrackDirection Direction { get; init; }
        public float Offset { get; init; }
        public int RouteListIndex { get; init; }
        public int TrackNodeIndex { get; init; }
        public float DistanceTravelled { get; init; }
    }
}
