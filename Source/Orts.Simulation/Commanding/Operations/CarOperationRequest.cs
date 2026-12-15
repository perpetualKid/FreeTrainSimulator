using System;

using MemoryPack;

using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A requested state for equipment on one car of the player train.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CarOperationRequest
    {
        public required CarOperation Operation { get; init; }

        public required bool? Enabled { get; init; }

        /// <summary>The selected car's slot in front-to-back train order.</summary>
        public required int? CarIndex { get; init; }

        public required string CarId { get; init; }

        /// <summary>The stock path relative to the trainsets folder.</summary>
        public required string StockPath { get; init; }

        public required bool? Flipped { get; init; }

        internal bool PayloadValid() => Operation is >= CarOperation.Handbrake and <= CarOperation.MainPower
            && Enabled.HasValue && CarIndex >= 0 && Flipped.HasValue
            && !string.IsNullOrWhiteSpace(CarId) && CarId.Length <= 256
            && !string.IsNullOrWhiteSpace(StockPath) && StockPath.Length <= 512 && StockPath[0] != '/'
            && !StockPath.Contains(':', StringComparison.Ordinal) && !StockPath.Contains('\\', StringComparison.Ordinal)
            && StockPath != ".." && !StockPath.StartsWith("../", StringComparison.Ordinal)
            && !StockPath.Contains("/../", StringComparison.Ordinal) && !StockPath.EndsWith("/..", StringComparison.Ordinal);
    }
}