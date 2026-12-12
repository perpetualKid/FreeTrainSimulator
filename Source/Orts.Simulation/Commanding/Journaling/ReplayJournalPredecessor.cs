using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable]
    internal sealed partial class ReplayJournalPredecessor
    {
        /// <summary>Gets the previous baseline identity in the header's session.</summary>
        public Guid BaselineId { get; }
        /// <summary>Gets the last drained batch number (zero for a header-only segment).</summary>
        public long BatchNumber { get; }
        /// <summary>Gets the last drained input sequence (zero if the segment had no inputs).</summary>
        public long InputSequence { get; }

        public ReplayJournalPredecessor(Guid baselineId, long batchNumber, long inputSequence)
        {
            if (baselineId == Guid.Empty || batchNumber < 0 || inputSequence < 0 || (batchNumber == 0 && inputSequence != 0))
                throw new ArgumentException("Invalid predecessor journal boundary.");
            BaselineId = baselineId;
            BatchNumber = batchNumber;
            InputSequence = inputSequence;
        }
    }
}