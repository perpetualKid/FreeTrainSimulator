using System.Collections.Immutable;

using FreeTrainSimulator.Simulation.Explore;

namespace FreeTrainSimulator.Simulation.Commanding.Journaling
{
    /// <summary>In-memory pilot recording bound to the rail definitions and optional path used by the session.</summary>
    public sealed record ExploreRecording
    {
        public required string RailRevision { get; init; }
        public required ExploreStart Start { get; init; }
        public required ImmutableArray<ExploreOperation> Operations { get; init; }
    }
}