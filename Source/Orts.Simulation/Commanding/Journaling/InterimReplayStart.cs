using System;
using System.Collections.Immutable;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed record InterimReplayStart
    {
        public required string FilePath { get; init; }
        public required int Segment { get; init; }
        public required long Batch { get; init; }
        public required ImmutableArray<byte> Digest { get; init; }
        public long Offset { get; init; }
        public Guid SegmentBaseline { get; init; }
        public Guid Session { get; init; }
        public double Clock { get; init; }
        public double? JournalTime { get; init; }
        public double? GameTime { get; init; }
        public bool? ExternalVigilance { get; init; }
        public string Route { get; init; }
        public string PathId { get; init; }
        public bool SignalCheckpointRequired { get; init; }
        public bool CapturesSlipperyTrackDraws { get; init; }
    }
}
