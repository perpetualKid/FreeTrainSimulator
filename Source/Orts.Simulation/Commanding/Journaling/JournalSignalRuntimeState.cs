using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalSignalRuntimeState
    {
        public required InternalBlockstate BlockState { get; init; }
        public required bool ForcePropagation { get; init; }
        public required ImmutableArray<(SignalAspectState Aspect, int DrawState)> Heads { get; init; }
    }
}