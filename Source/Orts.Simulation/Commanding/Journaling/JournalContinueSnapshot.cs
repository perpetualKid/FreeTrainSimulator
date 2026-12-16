using System.Collections.Immutable;

using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalContinueSnapshot
    {
        public required JournalSegmentBaseline Baseline { get; init; }
        public required ViewerSaveState Viewer { get; init; }
        public required int SegmentCount { get; init; }
        public required long BatchNumber { get; init; }
        public required long InputSequence { get; init; }
        public required float GameSpeed { get; init; }
        public ImmutableArray<byte> HistoryDigest { get; init; }
    }
}