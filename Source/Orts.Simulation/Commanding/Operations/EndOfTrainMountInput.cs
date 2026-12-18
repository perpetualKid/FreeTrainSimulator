using System.Collections.Immutable;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class EndOfTrainMountInput : JournalInput
    {
        public EndOfTrainMountInput(double clockTime) : base(clockTime) { }

        /// <summary>The generated display ID for a mount, or null for a removal.</summary>
        public required int? MountedDeviceId { get; init; }
        public required int TrainNumber { get; init; }
        public required int LeadIndex { get; init; }
        public required ImmutableArray<byte> ConsistHash { get; init; }
        public required ImmutableArray<byte> StockPathHash { get; init; }
        public required ImmutableArray<byte> StockDefinitionHash { get; init; }

        /// <summary>The relative mount locator; null for removal and older hash-only records.</summary>
        public string StockPath { get; init; }

        public override bool PayloadValid() => true;
    }
}