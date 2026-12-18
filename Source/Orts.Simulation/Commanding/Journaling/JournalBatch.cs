using System;
using System.Collections.Immutable;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed record JournalBatch
    {
        /// <summary>Capability of the owning baseline, attached by the playback spool.</summary>
        internal bool CapturesSlipperyTrackDraws { get; init; }

        /// <summary>Gets the one-based commit identity within the session.</summary>
        public required long Number { get; init; }
        /// <summary>Gets the one-based sequence of the first input, or of the next input for an empty batch.</summary>
        public required long FirstSequence { get; init; }
        /// <summary>Gets the scheduler clock (or the route clock in legacy mode) at the end of this batch.</summary>
        public required double ClockTime { get; init; }
        /// <summary>Gets the native route clock before any steps or inputs in this batch.</summary>
        public required double StartRouteClock { get; init; }
        /// <summary>Gets the native route clock after every step and input in this batch.</summary>
        public required double EndRouteClock { get; init; }
        /// <summary>Gets whether this batch belongs to a split-clock journal.</summary>
        public required bool SplitTimeline { get; init; }
        /// <summary>Gets the passive inputs; their sequences are FirstSequence plus their indices.</summary>
        public required ImmutableArray<IJournalInput> Inputs { get; init; }
        /// <summary>Gets the recorded step durations, or an empty array in a legacy batch.</summary>
        public required ImmutableArray<double> Steps { get; init; }
        /// <summary>Gets the number of completed steps before each input, or an empty array in a legacy batch.</summary>
        public required ImmutableArray<int> InputStepPositions { get; init; }

        /// <summary>Gets the scheduler clock after the specified number of completed steps.</summary>
        public double JournalTimeAtStep(double batchStartJournalTime, int stepPosition)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(stepPosition);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(stepPosition, Steps.Length);

            double clock = batchStartJournalTime;
            for (int index = 0; index < stepPosition; index++)
                clock += Steps[index];
            return clock;
        }
    }
}