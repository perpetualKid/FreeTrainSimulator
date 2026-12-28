using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.Content
{
    /// <summary>A native formation in its defined travel order.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record FormationModel : FormationModelHeader
    {
        public ImmutableArray<FormationVehicle> Vehicles { get; init; } = ImmutableArray<FormationVehicle>.Empty;
    }
}