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

        /// <summary>Full-demand force in newtons; zero for an unpowered vehicle, null when unknown.</summary>
        public double? TractiveForce { get; init; }

        /// <summary>Default effective service-brake force in newtons, or zero when no default is known.</summary>
        public required double ServiceBrakeForce { get; init; }
    }
}