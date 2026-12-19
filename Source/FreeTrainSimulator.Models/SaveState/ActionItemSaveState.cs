using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ActionItemSaveState
    {
        public ActionItemType ActionItemType { get; init; }
        public float Distance { get; init; }
        public float MaxSpeedLimit { get; init; }
        public float MaxSpeedSignal { get; init; }
        public float MaxTempSpeedLimit { get; init; }
        public int TrackSectionIndex { get; init; }
        public float RequiredSpeed { get; init; }
        public float ActivateDistance { get; init; }
        public float InsertedDistance { get; init; }
        public int RequestedTablePath { get; init; }
        public AiActionType NextActionType { get; init; }
        public float OriginalMaxTrainSpeed { get; init; }
        public SignalItemSaveState SignalItemSaveState { get; init; }
    }
}
