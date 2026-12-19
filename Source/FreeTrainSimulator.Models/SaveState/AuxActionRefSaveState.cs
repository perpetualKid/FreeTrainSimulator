using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record AuxActionRefSaveState
    {
        public AuxiliaryAction NextAction { get; init; }
        public float RequiredSpeed { get; init; }
        public float RequiredDistance { get; init; }
        public int RouteIndex { get; init; }
        public int SubRouteIndex { get; init; }
        public int TrackCircuitSectionIndex { get; init; }
        public Direction Direction { get; init; }
        public int TriggerDistance { get; init; }
        public bool GenericAction { get; init; }
        public int EndSignalIndex { get; init; }
        public int? Duration { get; init; }
        public int Delay { get; init; }
        public float BrakeSection { get; init; }
        public bool Absolute { get; init; }
        public bool WaitPointAction { get; init; }
        public LevelCrossingHornPattern LevelCrossingHornPattern { get; init; }
    }
}
