using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Base;

using MemoryPack;

namespace FreeTrainSimulator.Models.Content
{
    /// <summary>Browse metadata for a reusable vehicle definition.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    [ModelResolver("Vehicles", ".vehicle")]
    public partial record VehicleModelHeader : ModelBase
    {
        public override FolderModel Parent => _parent as FolderModel;

        public TrainCarType Category { get; init; }

        /// <summary>Declared propulsion classification, not an assessment of readiness to drive.</summary>
        public VehiclePropulsion Propulsion { get; init; }

        public VehicleLoadCapabilities LoadCapabilities { get; init; }
    }
}