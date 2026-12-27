using FreeTrainSimulator.Models.Base;

using MemoryPack;

namespace FreeTrainSimulator.Models.Content
{
    /// <summary>Reusable vehicle data for the native longitudinal motion model.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    [ModelResolver("Vehicles", ".vehicle")]
    public sealed partial record VehicleModel : ModelBase
    {
        public override FolderModel Parent => _parent as FolderModel;

        /// <summary>Vehicle mass in kilograms for the modeled load condition.</summary>
        public required double Mass { get; init; }

        /// <summary>Force in newtons at full traction demand; zero for an unpowered vehicle.</summary>
        public required double TractiveForce { get; init; }

        /// <summary>Effective longitudinal braking force in newtons at full service brake demand.</summary>
        public required double ServiceBrakeForce { get; init; }
    }
}