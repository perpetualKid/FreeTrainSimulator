namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>A pinned save's metadata and captured subsystem state.</summary>
    public sealed record GameSaveState
    {
        /// <summary>Header fields available to save discovery without opening the payload.</summary>
        public required GameSaveHeader Metadata { get; init; }

        /// <summary>Captured subsystem state and launch selections needed to reopen the save.</summary>
        public required GameSavePayload Payload { get; init; }
    }
}
