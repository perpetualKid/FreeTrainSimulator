using System.Collections.Generic;
using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record StationStopSaveState
    {
        public StationStopType StationStopType { get; init; }
        public int PlatformReference { get; init; }
        public int RouteIndex { get; init; }
        public int SubrouteIndex { get; init; }
        public int TrackCircuitSectionIndex { get; init; }
        public TrackDirection TrackDirection { get; init; }
        public int ExitSignal { get; init; }
        public bool HoldSignal { get; init; }
        public bool NoWaitSignal { get; init; }
        public bool NoClaimAllowed { get; init; }
        public bool CallOnAllowed { get; init; }
        public float StopOffset { get; init; }
        public int ArrivalTime { get; init; }
        public int DepartureTime { get; init; }
        public double ActualArrival { get; init; }
        public double ActualDeparture { get; init; }
        public bool StationStopPassed { get; init; }
        public ImmutableArray<int> ConnectionsWaiting { get; init; }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, int>> ConnectionsAwaitedEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> ConnectionsAwaited
        {
            get => SaveStateMap.Thaw(ConnectionsAwaitedEntries);
            init => ConnectionsAwaitedEntries = SaveStateMap.Freeze(value);
        }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, WaitInfoSaveState>> ConnnectionDetailsEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, WaitInfoSaveState> ConnnectionDetails
        {
            get => SaveStateMap.Thaw(ConnnectionDetailsEntries);
            init => ConnnectionDetailsEntries = SaveStateMap.Freeze(value);
        }

        public int? ActualMinStopTime { get; init; }
        public float? KeepClearFront { get; init; }
        public float? KeepClearRear { get; init; }
        public bool TerminalStop { get; init; }
        public bool ForcePosition { get; init; }
        public bool CloseupSignal { get; init; }
        public bool Closeup { get; init; }
        public bool RestrictPlatformToSignal { get; init; }
        public bool ExtendPlatformToSignal { get; init; }
        public bool EndStop { get; init; }
    }
}
