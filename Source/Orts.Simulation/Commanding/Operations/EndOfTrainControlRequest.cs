using System;

using MemoryPack;

using Orts.Simulation.RollingStocks.SubSystems;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A cab request directed at the original player train's fitted EOT.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record EndOfTrainControlRequest
    {
        public required EndOfTrainControl Control { get; init; }

        /// <summary>The requested latch state, present only for the emergency control.</summary>
        public required bool? EmergencyEnabled { get; init; }

        public required int? CarIndex { get; init; }

        public required string CarId { get; init; }

        /// <summary>The stock path relative to the EOT devices folder, not the device's generated display ID.</summary>
        public required string StockPath { get; init; }

        public required bool? Flipped { get; init; }

        internal bool PayloadValid() => Control is >= EndOfTrainControl.CommTest and <= EndOfTrainControl.EmergencyBrake
            && EmergencyEnabled.HasValue == (Control == EndOfTrainControl.EmergencyBrake)
            && CarIndex >= 0 && Flipped.HasValue
            && !string.IsNullOrWhiteSpace(CarId) && CarId.Length <= 256
            && !string.IsNullOrWhiteSpace(StockPath) && StockPath.Length <= 512 && StockPath[0] != '/'
            && !StockPath.Contains(':', StringComparison.Ordinal) && !StockPath.Contains('\\', StringComparison.Ordinal)
            && StockPath != ".." && !StockPath.StartsWith("../", StringComparison.Ordinal)
            && !StockPath.Contains("/../", StringComparison.Ordinal) && !StockPath.EndsWith("/..", StringComparison.Ordinal);
    }
}