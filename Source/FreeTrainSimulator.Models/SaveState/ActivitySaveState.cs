using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ActivitySaveState
    {
        public ImmutableArray<ActivityTaskSaveState> Tasks { get; init; }
        public int CurrentTask { get; init; }
        public double PreviousTrainSpeed { get; init; }
        public bool Completed { get; init; }
        public bool Succeeded { get; init; }
        public int StartTime { get; init; }
        public ImmutableArray<ActivityEventSaveState> Events { get; init; }
        public int TriggeredEvent { get; init; }
        public bool LogStationStops { get; init; }
        public string StationStopFile { get; init; }
        public int? DeferredCompletionEvent { get; init; }
    }
}
