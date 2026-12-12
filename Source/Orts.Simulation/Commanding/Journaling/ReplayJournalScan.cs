namespace Orts.Simulation.Commanding.Journaling
{

    internal sealed class ReplayJournalScan
    {
        /// <summary>Gets the validated session header.</summary>
        public ReplayJournalHeader Header { get; }
        /// <summary>Gets the byte offset immediately after the validated prefix.</summary>
        public long ValidLength { get; }
        /// <summary>Gets whether the file ended within a final batch.</summary>
        public bool IncompleteTail { get; }

        internal ReplayJournalScan(ReplayJournalHeader header, long validLength, bool incompleteTail)
        {
            Header = header;
            ValidLength = validLength;
            IncompleteTail = incompleteTail;
        }
    }
}