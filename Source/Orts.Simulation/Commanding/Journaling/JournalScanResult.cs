namespace Orts.Simulation.Commanding.Journaling
{

    internal sealed record JournalScanResult
    {
        /// <summary>Gets the validated session header.</summary>
        public required JournalHeader Header { get; init; }
        /// <summary>Gets the byte offset immediately after the validated prefix.</summary>
        public required long ValidLength { get; init; }
        /// <summary>Gets whether the file ended within a final batch.</summary>
        public required bool IncompleteTail { get; init; }
        /// <summary>Gets whether the journal records simulation step durations and input positions.</summary>
        public required bool RecordsSteps { get; init; }
        public required long LastBatchOffset { get; init; }
        public required double LastBatchStartClock { get; init; }
    }
}