using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TimetableTrainSaveState
    {
        public bool CloseUpStabling { get; init; }
        public bool Created { get; init; }
        public string CreatedAhead { get; init; }
        public string CreatedFromPool { get; init; }
        public string CreatedInPool { get; init; }
        public string ConsistName { get; init; }
        public PoolExitDirection CreatePoolDirection { get; init; }
        public float MaxAccelerationPassenger { get; init; }
        public float MaxDecelerationPassenger { get; init; }
        public float MaxAccelerationFreight { get; init; }
        public float MaxDecelerationFreight { get; init; }
        public int? ActivationTime { get; init; }
        public bool TriggeredActivationRequired { get; init; }
        public ImmutableArray<TriggerActivationSaveState> ActivationTriggerSaveStates { get; init; }
        public ImmutableArray<WaitInfoSaveState> WaitInfoSaveStates { get; init; }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, ImmutableArray<WaitInfoSaveState>>> WaitInfoAnySaveStatesEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Collection<WaitInfoSaveState>> WaitInfoAnySaveStates
        {
            get => SaveStateMap.ThawCollections(WaitInfoAnySaveStatesEntries);
            init => WaitInfoAnySaveStatesEntries = SaveStateMap.FreezeCollections(value);
        }

        public bool StableCallOn { get; init; }
        public int FormedTrainNumber { get; init; }
        public bool FormedStaticTrain { get; init; }
        public string ExitPool { get; init; }
        public int PoolAccessSection { get; init; }
        public int PoolStorageIndex { get; init; }
        public PoolExitDirection PoolExitDirection { get; init; }
        public int FormedFromTrainNumber { get; init; }
        public TimetableFormationCommand TimetableFormationCommand { get; init; }
        public int OriginalAiTrainNumber { get; init; }
        public bool InheritStationStop { get; init; }
        public bool FormsAtStation { get; init; }
        public AttachInfoSaveState AttachInfoSaveState { get; init; }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, ImmutableArray<DetachInfoSaveState>>> DetachInfoSaveStatesEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Collection<DetachInfoSaveState>> DetachInfoSaveStates
        {
            get => SaveStateMap.ThawCollections(DetachInfoSaveStatesEntries);
            init => DetachInfoSaveStatesEntries = SaveStateMap.FreezeCollections(value);
        }

        public TimetableTurntableControlSaveState TrainOnTurntableSaveState { get; init; }
        public ImmutableArray<int> ActiveDetaches { get; init; }
        public int DetachUnits { get; init; }
        public bool DetachPosition { get; init; }
        public bool DetachPending { get; init; }
        public ImmutableArray<int> PickupTrains { get; init; }
        public ImmutableArray<int> PickupStaticTrains { get; init; }
        public bool PickupStaticOnForms { get; init; }
        public bool PickupNeeded { get; init; }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, TransferInfoSaveState>> TransferStationDetailsSaveStatesEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, TransferInfoSaveState> TransferStationDetailsSaveStates
        {
            get => SaveStateMap.Thaw(TransferStationDetailsSaveStatesEntries);
            init => TransferStationDetailsSaveStatesEntries = SaveStateMap.Freeze(value);
        }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, ImmutableArray<TransferInfoSaveState>>> TransferTrainDetailSateStatesEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Collection<TransferInfoSaveState>> TransferTrainDetailSateStates
        {
            get => SaveStateMap.ThawCollections(TransferTrainDetailSateStatesEntries);
            init => TransferTrainDetailSateStatesEntries = SaveStateMap.FreezeCollections(value);
        }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, ImmutableArray<int>>> NeedAttachEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Collection<int>> NeedAttach
        {
            get => SaveStateMap.ThawCollections(NeedAttachEntries);
            init => NeedAttachEntries = SaveStateMap.FreezeCollections(value);
        }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, ImmutableArray<int>>> NeedStationTransferEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Collection<int>> NeedStationTransfer
        {
            get => SaveStateMap.ThawCollections(NeedStationTransferEntries);
            init => NeedStationTransferEntries = SaveStateMap.FreezeCollections(value);
        }

        [MemoryPackIgnore]
        public ImmutableArray<KeyValuePair<int, int>> NeedTrainTransferEntries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> NeedTrainTransfer
        {
            get => SaveStateMap.Thaw(NeedTrainTransferEntries);
            init => NeedTrainTransferEntries = SaveStateMap.Freeze(value);
        }

        public ImmutableArray<TimetableStartDelaySaveState> DelayedStarts { get; init; }
        public float ReverseAddedDelay { get; init; }
        public AiStartMovement DelayedStartState { get; init; }
        public bool DelayedStart { get; init; }
        public float RemainingDelay { get; init; }
        public ImmutableArray<float?> SpeedSettings { get; init; }
        public bool SpeedRestrictionActive { get; init; }
        public int? CruiseDelayMax { get; init; }
        public bool DriverOnlyOperation { get; init; }
        public bool ForceReversal { get; init; }
        public string Briefing { get; init; }
    }
}
