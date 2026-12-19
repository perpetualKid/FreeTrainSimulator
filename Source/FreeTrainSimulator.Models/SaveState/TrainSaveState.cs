using System;
using System.Collections.Generic;
using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrainSaveState
    {
        public ImmutableArray<TrainCarSaveState> TrainCars { get; init; }
        public int TrainNumber { get; init; }
        public string TrainName { get; init; }
        public double Speed { get; init; }
        public double InitialSpeed { get; init; }
        public double Acceleration { get; init; }
        public TrainType TrainType { get; init; }
        public MidpointDirection MultiUnitDirection { get; init; }
        public float MultiUnitThrottle { get; init; }
        public int MultiUnitGearboxIndex { get; init; }
        public float MultiUnitDynamicBrake { get; init; }
        public float DistributedPowerThrottle { get; init; }
        public float DistributedPowerDynamicBrake { get; init; }
        public DistributedPowerMode DistributedPowerMode { get; init; }
        public TrainBrakeSaveState TrainBrakeSaveState { get; init; }
        public TrackTravellerSaveState TravellerSaveState { get; init; }
        public int LeadLocomotive { get; init; }
        public float AiBrake { get; init; }
        public float SlipperySpotDistance { get; init; }
        public float SlipperySpotLength { get; init; }
        public float TrainMaximumSpeed { get; init; }
        public float AllowedMaximumSpeed { get; init; }
        public float AllowedSignalMaximumSpeed { get; init; }
        public float AllowedLimitMaximumSpeed { get; init; }
        public float AllowedTemporaryLimitMaximumSpeed { get; init; }
        public float AllowedAbsoluteSignalMaximumSpeed { get; init; }
        public float AllowedAbsoluteLimitMaximumSpeed { get; init; }
        public float AllowedAbsoluteTemporaryLimitMaximumSpeed { get; init; }
        public double BrakingTime { get; init; }
        public double ContinuousBrakingTime { get; init; }
        public double RunningTime { get; init; }
        public int IncorporatedTrainNumber { get; init; }
        public int IncorporatingTrainNumber { get; init; }
        public bool AuxTenderCoupled { get; init; }
        public bool TrainTilting { get; init; }
        public bool ClaimState { get; init; }
        public bool EvaluateTrainSpeed { get; init; }
        public int EvaluationIntervall { get; init; }
        public EvaluationLogContents EvaluationLogContents { get; init; }
        public string EvaluationFile { get; init; }
        public ImmutableArray<TrackCircuitPartialPathRouteSaveState> ValidRoutes { get; init; }
        public TrackCircuitRoutePathSaveState RoutePathSaveState { get; init; }
        public ImmutableArray<int> OccupiedTracks { get; init; }
        public ImmutableArray<int> HoldingSignals { get; init; }
        public ImmutableArray<StationStopSaveState> StationStopSaveStates { get; init; }
        public StationStopSaveState LastStationStop { get; init; }
        public bool AtStation { get; init; }
        public bool ReadyToDepart { get; init; }
        public bool CheckStations { get; init; }
        public int AttachToTrainNumber { get; init; }
        public string DisplayMessage { get; init; }
        public TimeSpan? Delay { get; init; }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, float>> PassedSignalSpeedsEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, float> PassedSignalSpeeds
        {
            get => SaveStateMap.Thaw(PassedSignalSpeedsEntries);
            init => PassedSignalSpeedsEntries = SaveStateMap.Freeze(value);
        }

        public ImmutableArray<int> LastPassedSignals { get; init; }
        public int LoopSection { get; init; }
        public ImmutableArray<AuthoritySaveState> AuthoritySaveStates { get; init; }
        public int ServiceTrafficTime { get; init; }
        public ImmutableArray<ServiceTrafficItemSaveState> ServiceTrafficItemSaveStates { get; init; }
        public TrainControlMode TrainControlMode { get; init; }
        public OutOfControlReason OutOfControlReason { get; init; }
        public double DistanceTravelled { get; init; }
        public ImmutableArray<TrackCircuitPositionSaveState> PresentPositions { get; init; }
        public ImmutableArray<TrackCircuitPositionSaveState> PreviousPositions { get; init; }
        public ImmutableArray<ActionItemSaveState> DistanceTravelledActions { get; init; }
        public bool Pathless { get; init; }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, ImmutableArray<ImmutableArray<KeyValuePair<int, int>>>>> DeadlockInfoEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, List<Dictionary<int, int>>> DeadlockInfo
        {
            get => SaveStateMap.ThawDeadlocks(DeadlockInfoEntries);
            init => DeadlockInfoEntries = SaveStateMap.FreezeDeadlocks(value);
        }

        public ImmutableArray<AuxActionRefSaveState> AuxActionsSaveStates { get; init; }
        public AiTrainSaveState AiTrainSaveState { get; init; }
        public TimetableTrainSaveState TimetableTrainSaveState { get; init; }
        public float? MultiUnitReverser { get; init; }
        public bool IndependentDistributedPowerBrake { get; init; }
        /// <summary>Wind speed in metres per second sampled for the next wagon update.</summary>
        public float PhysicsWindSpeed { get; init; }
        /// <summary>Wind direction in degrees sampled for the next wagon update.</summary>
        public float PhysicsWindDirection { get; init; }
    }
}
