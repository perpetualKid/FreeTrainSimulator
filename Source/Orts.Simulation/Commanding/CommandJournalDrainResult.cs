namespace Orts.Simulation.Commanding
{
    /// <summary>The outcome of stopping and draining a command journal recording.</summary>
    public readonly record struct CommandJournalDrainResult
    {
        /// <summary>Whether the recording ended without a terminal failure.</summary>
        public bool CompletedCleanly { get; }

        /// <summary>The number of accepted inputs without durable acknowledgement. Unacknowledged bytes may still be present on disk.</summary>
        public int UnacknowledgedInputCount { get; }

        internal CommandJournalDrainResult(bool completedCleanly, int unacknowledgedInputCount)
        {
            CompletedCleanly = completedCleanly;
            UnacknowledgedInputCount = unacknowledgedInputCount;
        }
    }
}