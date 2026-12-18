using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalContinuationHeader
    {
        public required Guid SessionId { get; init; }
        public required Guid BaselineId { get; init; }
        public required long PartNumber { get; init; }
        public required long NextBatch { get; init; }
        public required long NextSequence { get; init; }
        public required double ClockTime { get; init; }
        public required string PreviousChecksum { get; init; }
    }
}