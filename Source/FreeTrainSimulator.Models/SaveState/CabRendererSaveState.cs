using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Active screen names in cab display-index order.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CabRendererSaveState
    {
        public ImmutableArray<string> ActiveScreens { get; init; } = [];
    }
}
