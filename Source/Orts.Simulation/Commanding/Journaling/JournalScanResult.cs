using System.Collections.Immutable;

namespace Orts.Simulation.Commanding.Journaling
{

    internal sealed record JournalScanResult
    {
        /// <summary>Gets the validated session header.</summary>
        public required JournalHeader Header { get; init; }
        /// <summary>Gets the byte offset immediately after the validated prefix in the final physical file.</summary>
        public required long ValidLength { get; init; }
        public required ImmutableArray<JournalFileExtent> Files { get; init; }
        /// <summary>Gets the zero-based index of the last validated physical file.</summary>
        public required long LastPart { get; init; }
        /// <summary>Gets the last validated physical file, even when full extents were not collected.</summary>
        public required string LastPartPath { get; init; }
        /// <summary>Gets whether the file ended within a final batch.</summary>
        public required bool IncompleteTail { get; init; }
        /// <summary>Gets whether the journal records simulation step durations and input positions.</summary>
        public required bool RecordsSteps { get; init; }
        public required long LastBatchOffset { get; init; }
        /// <summary>Gets the scheduler clock (or the route clock in legacy mode) at the start of the last batch.</summary>
        public required double LastBatchStartClock { get; init; }
        /// <summary>Gets the native route clock at the start of the last batch.</summary>
        public required double LastBatchStartRouteClock { get; init; }
    }
}