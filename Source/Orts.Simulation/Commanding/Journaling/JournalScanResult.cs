namespace Orts.Simulation.Commanding.Journaling
{

    internal sealed class JournalScanResult
    {
        /// <summary>Gets the validated session header.</summary>
        public JournalHeader Header { get; }
        /// <summary>Gets the byte offset immediately after the validated prefix.</summary>
        public long ValidLength { get; }
        /// <summary>Gets whether the file ended within a final batch.</summary>
        public bool IncompleteTail { get; }
        /// <summary>Gets whether the journal records simulation step durations and input positions.</summary>
        public bool RecordsSteps { get; }
        public long LastBatchOffset { get; }
        public double LastBatchStartClock { get; }

        internal JournalScanResult(JournalHeader header, long validLength, bool incompleteTail, bool recordsSteps, long lastBatchOffset, double lastBatchStartClock)
        {
            Header = header;
            ValidLength = validLength;
            IncompleteTail = incompleteTail;
            RecordsSteps = recordsSteps;
            LastBatchOffset = lastBatchOffset;
            LastBatchStartClock = lastBatchStartClock;
        }
    }
}