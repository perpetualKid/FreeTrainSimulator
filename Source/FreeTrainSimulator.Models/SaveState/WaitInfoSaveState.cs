using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record WaitInfoSaveState
    {
        public WaitInfoType WaitInfoType { get; init; }
        public bool ActiveWait { get; init; }
        public int ActiveRouteIndex { get; init; }
        public int ActiveSubrouteIndex { get; init; }
        public int ActiveSectionIndex { get; init; }
        public int TrainNumber { get; init; }
        public int? MaxDelay { get; init; }
        public int? OwnDelay { get; init; }
        public bool? NotStarted { get; init; }
        public bool? AtStart { get; init; }
        public int? WaitTrigger { get; init; }
        public int? WaitEndTrigger { get; init; }
        public int WaitingTrainSubpathIndex { get; init; }
        public int WaitingTrainRouteIndex { get; init; }
        public int StationIndex { get; init; }
        public int? HoldTime { get; init; }
        public TrackCircuitPartialPathRouteSaveState CheckPath { get; init; }
        public PathCheckDirection CheckDirection { get; init; }


    }
}
