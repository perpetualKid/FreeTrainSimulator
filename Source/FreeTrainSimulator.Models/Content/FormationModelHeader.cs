using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Base;

using MemoryPack;

namespace FreeTrainSimulator.Models.Content
{
    /// <summary>Browse metadata for a folder-owned train formation.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    [ModelResolver("Formations", ".formation")]
    public partial record FormationModelHeader : ModelBase
    {
        public override FolderModel Parent => _parent as FolderModel;

        /// <summary>Number of vehicle occurrences, including repeated definitions.</summary>
        public int VehicleCount { get; init; }

        /// <summary>Number of occurrences classified as powered, regardless of available force data.</summary>
        public int PoweredVehicleCount { get; init; }

        /// <summary>Propulsion classifications present in the formation when it was imported.</summary>
        public VehiclePropulsion PropulsionKinds { get; init; }

        [MemoryPackIgnore]
        public int UnpoweredVehicleCount => VehicleCount - PoweredVehicleCount;
    }
}