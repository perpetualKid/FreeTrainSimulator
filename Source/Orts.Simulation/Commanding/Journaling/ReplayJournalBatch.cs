using System;
using System.Collections.Generic;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed class ReplayJournalBatch
    {
        /// <summary>Gets the one-based commit identity within the session.</summary>
        public long Number { get; }
        /// <summary>Gets the one-based sequence of the first input, or of the next input for an empty batch.</summary>
        public long FirstSequence { get; }
        /// <summary>Gets the simulation clock at the end of the committed boundary.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the passive inputs; their sequences are FirstSequence plus their indices.</summary>
        public IReadOnlyList<IReplayJournalInput> Inputs { get; }

        internal ReplayJournalBatch(long number, long firstSequence, double clockTime, IReplayJournalInput[] inputs)
        {
            Number = number;
            FirstSequence = firstSequence;
            ClockTime = clockTime;
            Inputs = Array.AsReadOnly(inputs);
        }
    }
}