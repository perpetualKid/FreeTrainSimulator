using System.Collections.Immutable;


using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>One passing path and its train eligibility details.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DeadlockPathInfoSaveState
    {
        public string Name { get; init; }
        public TrackCircuitPartialPathRouteSaveState PathInfo { get; init; }
        public ImmutableArray<string> Groups { get; init; }
        public float UsableLength { get; init; }
        public int EndSectionIndex { get; init; }
        public int LastUsableSectionIndex { get; init; }
        public ImmutableArray<int> AllowedTrains { get; init; }
    }
}
