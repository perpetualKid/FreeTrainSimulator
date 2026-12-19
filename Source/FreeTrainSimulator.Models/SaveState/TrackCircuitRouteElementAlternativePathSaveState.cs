using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>An alternative path boundary for a route element.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitRouteElementAlternativePathSaveState
    {
        public int PathIndex { get; init; }
        public int TrackCircuitSectionIndex { get; init; }
    }
}
