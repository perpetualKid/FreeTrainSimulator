using System;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ActivityTaskSaveState
    {
        public bool? Completed { get; init; }
        public TimeSpan CompletedAt { get; init; }
        public string Message { get; init; }
        public TimeSpan ScheduledArrival { get; init; }
        public TimeSpan ScheduledDeparture { get; init; }
        public TimeSpan? ActualArrival { get; init; }
        public TimeSpan? ActualDeparture { get; init; }
        public int PlatformEnd1 { get; init; }
        public int PlatformEnd2 { get; init; }
        public double BooardingTime { get; init; }
        public double BoardingEndTime { get; init; }
        public int TimerCheck { get; init; }
        public bool Arrived { get; init; }
        public bool ReadyToDepart { get; init; }
        public float DistanceToSignal { get; init; }
    }
}
