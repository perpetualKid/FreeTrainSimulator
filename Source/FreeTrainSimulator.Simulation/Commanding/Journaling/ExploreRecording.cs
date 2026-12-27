using System.Collections.Immutable;

using FreeTrainSimulator.Simulation.Explore;

namespace FreeTrainSimulator.Simulation.Commanding.Journaling
{
    /// <summary>In-memory Explore recording bound to its rail, path, and motion inputs.</summary>
    public sealed record ExploreRecording
    {
        public required string RailRevision { get; init; }
        public required ExploreStart Start { get; init; }
        /// <summary>Folder-local formation ID, absent for a rates-only pilot.</summary>
        public string FormationId { get; init; }
        /// <summary>Revision of the ordered formation and vehicle data consumed by the run.</summary>
        public string FormationRevision { get; init; }
        /// <summary>Only populated for runs without a native formation.</summary>
        public ExploreDriveRates PilotRates { get; init; }
        public required ImmutableArray<ExploreOperation> Operations { get; init; }
    }
}