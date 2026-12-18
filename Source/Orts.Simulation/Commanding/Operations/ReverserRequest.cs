using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A manual-only request to step the original player lead's discrete reverser.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ReverserRequest
    {
        /// <summary>True steps toward forward; false steps toward reverse.</summary>
        public required bool? Forward { get; init; }

        /// <summary>The lead locomotive's slot in the original player consist.</summary>
        public required int? LeadIndex { get; init; }

        /// <summary>The lead locomotive's car identifier.</summary>
        public required string LeadCarId { get; init; }

        /// <summary>The lead locomotive's stock path relative to the trainsets folder.</summary>
        public required string LeadStockPath { get; init; }

        /// <summary>Whether the active cab faces against the train's forward orientation.</summary>
        public required bool? CabOpposesTrain { get; init; }

        /// <summary>The cab-relative notch before the request.</summary>
        public required MidpointDirection? StartingDirection { get; init; }

        internal bool PayloadValid() => Forward.HasValue && LeadIndex >= 0 && CabOpposesTrain.HasValue
            && StartingDirection is MidpointDirection.Forward or MidpointDirection.N or MidpointDirection.Reverse
            && !string.IsNullOrWhiteSpace(LeadCarId) && !string.IsNullOrWhiteSpace(LeadStockPath);
    }
}
