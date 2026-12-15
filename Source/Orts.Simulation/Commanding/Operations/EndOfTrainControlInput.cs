using System.Collections.Immutable;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks.SubSystems;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class EndOfTrainControlInput : JournalInput
    {
        public EndOfTrainControlInput(double clockTime) : base(clockTime) { }

        public required EndOfTrainControl Control { get; init; }
        public required bool? EmergencyEnabled { get; init; }
        public required int CarIndex { get; init; }
        public required bool Flipped { get; init; }

        /// <summary>SHA-256 of the UTF-8 car ID, a NUL separator, and the normalized relative stock path.</summary>
        public required ImmutableArray<byte> ReceiverHash { get; init; }

        public override bool PayloadValid() => true;
    }
}