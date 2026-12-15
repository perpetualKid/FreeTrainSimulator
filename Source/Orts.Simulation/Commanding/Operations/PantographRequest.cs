using MemoryPack;

using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A request to raise or lower a numbered pantograph on the player train.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class PantographRequest
    {
        /// <summary>Gets the one-based pantograph number.</summary>
        public required int Number { get; init; }

        /// <summary>Gets the requested position; null denotes a missing wire value.</summary>
        public required bool? Raised { get; init; }

        internal bool PayloadValid() => Number >= 1 && Number <= Pantographs.MaxPantoID && Raised.HasValue;
    }
}