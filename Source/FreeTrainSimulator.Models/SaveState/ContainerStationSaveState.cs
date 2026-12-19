using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ContainerStationSaveState
    {
        public int ContainerStationId { get; init; }
        public ContainerStationStatus ContainerStationStatus { get; init; }
        public Matrix ContainerPosition { get; init; }
        public float VerticalOffset { get; init; }
        /// <summary>Stack snapshots in route slot order.</summary>
        public ImmutableArray<ContainerStackItem> ContainerStacks { get; init; }
    }
}
