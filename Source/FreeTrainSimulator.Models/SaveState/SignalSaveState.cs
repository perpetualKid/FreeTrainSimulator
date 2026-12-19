using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Persisted routing and control state for one signal.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record SignalSaveState
    {
        public int SignalIndex { get; init; }
        public TrackCircuitPartialPathRouteSaveState SignalRoute { get; init; }
        public int EnabledTrainNumber { get; init; }
        public ImmutableArray<int> NextActiveSignals { get; init; }
        public int TrainRouteIndex { get; init; }
        public SignalHoldState HoldState { get; init; }
        public ImmutableArray<int> JunctionsPassed { get; init; }
        public bool FullRoute { get; init; }
        public bool AllowPartialRoute { get; init; }
        public bool PropagatedAhead { get; init; }
        public bool PropagatedPreviously { get; init; }
        public bool ForcePropagationOnApproachControl { get; init; }
        public int SignalNumClearAheadActive { get; init; }
        public int RequestedNumClearAhead { get; init; }
        public bool ApproachControlCleared { get; init; }
        public bool ApproachControlSet { get; init; }
        public bool ClaimLocked { get; init; }
        public SignalPermission OverridePermission { get; init; }
        public ImmutableArray<(int, int)> LockedTrains { get; init; }
    }
}
