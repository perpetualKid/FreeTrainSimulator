using System.Collections.Immutable;

using FreeTrainSimulator.Models.Base;

using MemoryPack;

namespace FreeTrainSimulator.Models.Content
{
    /// <summary>A native formation in its defined travel order.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    [ModelResolver("Formations", ".formation")]
    public sealed partial record FormationModel : ModelBase
    {
        public override FolderModel Parent => _parent as FolderModel;

        public ImmutableArray<FormationVehicle> Vehicles { get; init; } = ImmutableArray<FormationVehicle>.Empty;
    }
}