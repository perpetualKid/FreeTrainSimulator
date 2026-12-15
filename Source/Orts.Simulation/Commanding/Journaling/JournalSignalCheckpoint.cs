using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalSignalCheckpoint
    {
        public required ImmutableArray<byte> TopologyDigest { get; init; }
        public required ImmutableArray<Direction?> OwnerDirections { get; init; }
        public required ImmutableArray<JournalSignalRuntimeState> RuntimeStates { get; init; }
        public required int UpdateCursor { get; init; }
    }
}