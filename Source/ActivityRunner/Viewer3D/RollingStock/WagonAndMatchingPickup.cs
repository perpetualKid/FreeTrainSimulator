using FreeTrainSimulator.Common.Position;

using Orts.Formats.Msts.Models;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

namespace Orts.ActivityRunner.Viewer3D.RollingStock
{
    /// <summary>
    /// A wagon or locomotive intake and the pickup that can supply it.
    /// </summary>
    internal sealed record WagonAndMatchingPickup
    {
        /// <summary>The matching world pickup.</summary>
        public required PickupObject Pickup { get; init; }

        /// <summary>The wagon or locomotive that owns the intake.</summary>
        public required MSTSWagon Wagon { get; init; }

        /// <summary>The steam locomotive supplied through the tender, if applicable.</summary>
        public MSTSLocomotive SteamLocomotiveWithTender { get; init; }

        /// <summary>The intake that matched the pickup.</summary>
        public IntakePoint IntakePoint { get; init; }

        /// <summary>The world tile containing the pickup.</summary>
        public Tile Tile { get; init; }

        /// <summary>The controller selected when refilling starts, if applicable.</summary>
        public MSTSNotchController Controller { get; set; }
    }
}
