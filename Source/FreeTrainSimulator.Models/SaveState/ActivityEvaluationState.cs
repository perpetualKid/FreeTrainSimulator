using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ActivityEvaluationState
    {
        public int CouplerBreaks { get; init; }
        public int TravellingTooFast { get; init; }
        public int TrainOverTurned { get; init; }
        public int BrakedHoseSnapped { get; init; }
        public double DistanceTravelled { get; init; }
        public int FullTrainBrakeUnder8kmh { get; init; }
        public int FullBrakeAbove16kmh { get; init; }
        public int OverSpeedCoupling { get; init; }
        public int EmergencyButtonStopped { get; init; }
        public int EmergencyButtonMoving { get; init; }
        public int OverSpeed { get; init; }
        public double OverSpeedInitialTime { get; init; }
        public double OverSpeedTime { get; init; }
        public int DepartBeforeBoarding { get; init; }
        public bool AutoPilotRunning { get; init; }
        public double AutoPilotInitialTime { get; init; }
        public double AutoPilotTime { get; init; }
    }
}
