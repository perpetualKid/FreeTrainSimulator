using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ExplorerSignalInput : JournalInput
    {
        public ExplorerSignalInput(double clockTime) : base(clockTime) { }

        public required Direction Direction { get; init; }
        public required bool Reset { get; init; }
        public required int SignalIndex { get; init; }
        public required int RouteIndex { get; init; }
        public required ImmutableArray<byte> BoundaryDigest { get; init; }

        public override bool PayloadValid() => true;
    }
}