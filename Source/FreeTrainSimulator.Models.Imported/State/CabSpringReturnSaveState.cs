using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    /// <summary>A released selected-speed cab lever still returning to neutral.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CabSpringReturnSaveState
    {
        public required int ControllerId { get; init; }
        public required CruiseControllerPosition Detent { get; init; }
        public required CruiseControllerPosition DisplayedDetent { get; init; }
        public required double ElapsedSeconds { get; init; }
        public required bool MovedForward { get; init; }
        public required bool MovedAft { get; init; }
    }
}