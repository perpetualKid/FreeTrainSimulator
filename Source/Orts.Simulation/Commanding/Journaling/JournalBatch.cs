using System;
using System.Collections.Generic;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed class JournalBatch
    {
        /// <summary>Gets the one-based commit identity within the session.</summary>
        public long Number { get; }
        /// <summary>Gets the one-based sequence of the first input, or of the next input for an empty batch.</summary>
        public long FirstSequence { get; }
        /// <summary>Gets the simulation clock at the end of the committed boundary.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the passive inputs; their sequences are FirstSequence plus their indices.</summary>
        public IReadOnlyList<IJournalInput> Inputs { get; }
        /// <summary>Gets the recorded step durations, or an empty array in a legacy batch.</summary>
        public double[] Steps { get; }
        /// <summary>Gets the number of completed steps before each input, or an empty array in a legacy batch.</summary>
        public int[] InputStepPositions { get; }

        internal JournalBatch(long number, long firstSequence, double clockTime, IJournalInput[] inputs, double[] steps, int[] inputStepPositions)
        {
            Number = number;
            FirstSequence = firstSequence;
            ClockTime = clockTime;
            Inputs = Array.AsReadOnly(inputs);
            Steps = steps;
            InputStepPositions = inputStepPositions;
        }
    }
}