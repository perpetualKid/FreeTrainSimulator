using MemoryPack;

namespace FreeTrainSimulator.Models.Content
{
    /// <summary>One ordered occurrence of a vehicle in a formation.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record FormationVehicle
    {
        /// <summary>Vehicle definition ID within the same content folder.</summary>
        public required string VehicleId { get; init; }

        /// <summary>Whether this vehicle faces opposite the formation's defined direction.</summary>
        public bool Reversed { get; init; }
    }
}