using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>A train?s saved observation of a signal or speed limit.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record SignalItemSaveState
    {
        public SignalItemType SignalItemType { get; init; }
        public SignalItemFindState SignalItemState { get; init; }
        public int SignalIndex { get; init; }
        public float DistanceFound { get; init; }
        public float DistanceTrain { get; init; }
        public float DistanceObject { get; init; }
        public float PassengerSpeed { get; init; }
        public float FreightSpeed { get; init; }
        public bool Flag { get; init; }
        public float ActualSpeed { get; init; }
        public bool Processed { get; init; }
    }
}
