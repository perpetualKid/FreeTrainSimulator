using System.Collections.Immutable;

using FreeTrainSimulator.Common.Position;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public readonly partial record struct ContainerStackItem
    {
        /// <summary>Whether the route's stack slot is available for a container.</summary>
        public bool Usable { get; init; }

        /// <summary>Containers in bottom-to-top order, or a default array for an unallocated stack.</summary>
        public ImmutableArray<ContainerSaveState> Containers { get; init; }

        /// <summary>Settled world poses in container order, independent of the wagon-relative transform.</summary>
        public ImmutableArray<WorldPosition> SettledPositions { get; init; }
    }
}