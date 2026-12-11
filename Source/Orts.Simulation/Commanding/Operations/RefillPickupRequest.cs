using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Tile-local world pickup identity and the initial state of a locomotive refill hold.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record RefillPickupRequest
    {
        /// <summary>World tile X owning the pickup.</summary>
        public required short? TileX { get; init; }

        /// <summary>World tile Z owning the pickup.</summary>
        public required short? TileZ { get; init; }

        /// <summary>Object ID within that tile.</summary>
        public required uint? ObjectId { get; init; }

        /// <summary>Pickup type, also selecting the fuel or water controller.</summary>
        public required PickupType Type { get; init; }

        /// <summary>The car slot containing the selected intake.</summary>
        public required int? IntakeCarIndex { get; init; }

        /// <summary>The slot of the selected intake on its car.</summary>
        public required int? IntakeIndex { get; init; }

        /// <summary>The locomotive slot owning the controller, which may differ from the intake car.</summary>
        public required int? ControllerCarIndex { get; init; }

        /// <summary>The feed rate of the selected pickup.</summary>
        public required float? FeedRate { get; init; }

        /// <summary>The fraction at press, before the controller starts increasing.</summary>
        public required float? InitialFraction { get; init; }

        /// <summary>The actual normalized controller step size used for the hold.</summary>
        public required float? StepSize { get; init; }

        /// <summary>The controller limit targeted by the hold.</summary>
        public required float? Maximum { get; init; }

        internal bool IsValid() => TileX.HasValue && TileZ.HasValue && ObjectId.HasValue
            && Type is PickupType.FuelDiesel or PickupType.FuelCoal or PickupType.FuelWater
            && IntakeCarIndex >= 0 && IntakeIndex >= 0 && ControllerCarIndex >= 0
            && FeedRate.HasValue && float.IsFinite(FeedRate.Value) && FeedRate > 0
            && InitialFraction is >= 0 and <= 0.99f
            && StepSize.HasValue && float.IsFinite(StepSize.Value) && StepSize > 0
            && Maximum is > 0 and <= 1 && InitialFraction < Maximum;
    }
}