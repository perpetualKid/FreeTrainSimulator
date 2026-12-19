using System.Collections.Immutable;


using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Subpaths, alternatives, waiting points, and reversals for a train route.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitRoutePathSaveState
    {
        public int ActivePath { get; init; }
        public int ActiveAlternativePath { get; init; }
        public ImmutableArray<TrackCircuitPartialPathRouteSaveState> RoutePaths { get; init; }
        public ImmutableArray<TrackCircuitPartialPathRouteSaveState> AlternativePaths { get; init; }
        public ImmutableArray<ImmutableArray<int>> Waitpoints { get; init; }
        public ImmutableArray<int> LoopEnd { get; init; }
        public int OriginalSubPath { get; init; }
        public ImmutableArray<TrackCircuitReversalInfoSaveState> ReversalInfoSaveStates { get; init; }
    }
}
