using System.Collections.Immutable;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed record JournalBatch
    {
        /// <summary>Gets the one-based commit identity within the session.</summary>
        public required long Number { get; init; }
        /// <summary>Gets the one-based sequence of the first input, or of the next input for an empty batch.</summary>
        public required long FirstSequence { get; init; }
        /// <summary>Gets the simulation clock at the end of the committed boundary.</summary>
        public required double ClockTime { get; init; }
        /// <summary>Gets the passive inputs; their sequences are FirstSequence plus their indices.</summary>
        public required ImmutableArray<IJournalInput> Inputs { get; init; }
        /// <summary>Gets the recorded step durations, or an empty array in a legacy batch.</summary>
        public required ImmutableArray<double> Steps { get; init; }
        /// <summary>Gets the number of completed steps before each input, or an empty array in a legacy batch.</summary>
        public required ImmutableArray<int> InputStepPositions { get; init; }
    }
}