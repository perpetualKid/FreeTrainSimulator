namespace FreeTrainSimulator.Models.Imported.Persistence
{
    /// <summary>A pinned save listed in a recovery run.</summary>
    public sealed record SaveTimelineCheckpoint
    {
        /// <summary>Path to the standalone save.</summary>
        public required string SavePath { get; init; }

        /// <summary>The sidecar names a replay marker; this does not verify the save binding or journal.</summary>
        public required bool HasMarkerLink { get; init; }
    }
}