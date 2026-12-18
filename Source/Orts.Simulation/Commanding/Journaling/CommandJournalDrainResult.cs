namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>The outcome of stopping and draining a command journal recording.</summary>
    public sealed record CommandJournalDrainResult
    {
        /// <summary>Whether the recording ended without a terminal failure.</summary>
        public bool CompletedCleanly { get; internal init; }

        /// <summary>The number of accepted inputs without durable acknowledgement. Unacknowledged bytes may still be present on disk.</summary>
        public int UnacknowledgedInputCount { get; internal init; }

        /// <summary>Previously unsubmitted inputs durably acknowledged in the final batch. Excludes earlier batches joined or retried during stop.</summary>
        public int FinalBatchInputCount { get; internal init; }
    }
}