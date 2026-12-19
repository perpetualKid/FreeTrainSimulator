using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>A saved track circuit and its pin choices within a route.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitRouteElementSaveState
    {
        public int TrackCircuitSectionIndex { get; init; }
        public TrackDirection Direction { get; init; }
        public ImmutableArray<TrackDirection> OutPin { get; init; }
        public TrackCircuitRouteElementAlternativePathSaveState AlternativePathStart { get; init; }
        public TrackCircuitRouteElementAlternativePathSaveState AlternativePathEnd { get; init; }
        public bool FacingPoint { get; init; }
        public int AlternativePathIndex { get; init; }
        public int MovingTableApproachPath { get; init; }
    }
}
