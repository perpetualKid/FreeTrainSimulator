using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A requested state for equipment on one car of the player train.</summary>
    [MemoryPackable(GenerateType.VersionTolerant)]
    public sealed partial record CarOperationRequest
    {
        [MemoryPackOrder(0)]
        public required CarOperation Operation { get; init; }

        [MemoryPackOrder(1)]
        public required bool? Enabled { get; init; }

        /// <summary>The selected car's slot in front-to-back train order.</summary>
        [MemoryPackOrder(2)]
        public required int? CarIndex { get; init; }

        [MemoryPackOrder(3)]
        public required string CarId { get; init; }

        /// <summary>The stock path relative to the trainsets folder.</summary>
        [MemoryPackOrder(4)]
        public required string StockPath { get; init; }

        [MemoryPackOrder(5)]
        public required bool? Flipped { get; init; }

        internal bool IsValid() => Operation is >= CarOperation.Handbrake and <= CarOperation.MainPower
            && Enabled.HasValue && CarIndex >= 0 && Flipped.HasValue
            && !string.IsNullOrWhiteSpace(CarId) && CarId.Length <= 256
            && !string.IsNullOrWhiteSpace(StockPath) && StockPath.Length <= 512 && StockPath[0] != '/'
            && !StockPath.Contains(':', StringComparison.Ordinal) && !StockPath.Contains('\\', StringComparison.Ordinal)
            && StockPath != ".." && !StockPath.StartsWith("../", StringComparison.Ordinal)
            && !StockPath.Contains("/../", StringComparison.Ordinal) && !StockPath.EndsWith("/..", StringComparison.Ordinal);
    }
}