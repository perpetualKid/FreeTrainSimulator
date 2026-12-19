using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record AccessPathDetailSaveState
    {
        public TrackCircuitPartialPathRouteSaveState AccessPath { get; init; }
        public TrackTravellerSaveState AccessTraveller { get; init; }
        public string AccessPathName { get; init; }
        public int TableExitIndex { get; init; }
        public int TableVectorIndex { get; init; }
        public float TableMiddleEntry { get; init; }
        public float TableMiddleExit { get; init; }
        public float TableApproachOffset { get; init; }
    }
}
