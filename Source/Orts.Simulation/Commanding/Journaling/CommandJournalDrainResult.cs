namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>The outcome of stopping and draining a command journal recording.</summary>
    public readonly record struct CommandJournalDrainResult
    {
        /// <summary>Whether the recording ended without a terminal failure.</summary>
        public bool CompletedCleanly { get; }

        /// <summary>The number of accepted inputs without durable acknowledgement. Unacknowledged bytes may still be present on disk.</summary>
        public int UnacknowledgedInputCount { get; }

        /// <summary>Previously unsubmitted inputs durably acknowledged in the final batch. Excludes earlier batches joined or retried during stop.</summary>
        public int FinalBatchInputCount { get; }

        internal CommandJournalDrainResult(bool completedCleanly, int unacknowledgedInputCount, int finalBatchInputCount)
        {
            CompletedCleanly = completedCleanly;
            UnacknowledgedInputCount = unacknowledgedInputCount;
            FinalBatchInputCount = finalBatchInputCount;
        }
    }
}