using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TimetablePoolDetailSaveState
    {
        public TrackCircuitPartialPathRouteSaveState StoragePath { get; init; }
        public TrackTravellerSaveState StoragePathTraveller { get; init; }
        public TrackTravellerSaveState StoragePathReverseTraveller { get; init; }
        public string StorageName { get; init; }
        public ImmutableArray<TrackCircuitPartialPathRouteSaveState> AccessPaths { get; init; }
        public ImmutableArray<int> StoredUnits { get; init; }
        public ImmutableArray<int> ClaimedUnits { get; init; }
        public float StorageLength { get; init; }
        public float StorageOffset { get; init; }
        public int TableExitIndex { get; init; }
        public int TableVectorIndex { get; init; }
        public float TableMiddleEntry { get; init; }
        public float TableMiddleExit { get; init; }
        public float RemainingLength { get; init; }
        public int? MaxStoredUnits { get; init; }
    }
}
