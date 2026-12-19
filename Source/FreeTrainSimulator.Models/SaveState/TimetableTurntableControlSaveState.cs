using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TimetableTurntableControlSaveState
    {
        public int ParentIndex { get; init; }
        public string PoolName { get; init; }
        public MovingTableState MovingTableState { get; init; }
        public MovingTableAction MovingTableAction { get; init; }
        public int StoragePathIndex { get; init; }
        public int AccessPathIndex { get; init; }
        public bool ReverseFormation { get; init; }
        public int TurnTableExit { get; init; }
        public float ClearingDistance { get; init; }
        public float TrainSpeedMax { get; init; }
        public float TrainSpeedSignal { get; init; }
        public float TrainSpeedLimit { get; init; }
        public float StopPositionOnTurntable { get; init; }
        public bool TrainOnTable { get; init; }
        public int? TrainNumber { get; init; }
        public bool FrontOnBoard { get; init; }
        public bool RearOnBoard { get; init; }
    }
}
