using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record BrakeSystemSaveState
    {
        public float BrakeLine1Pressure { get; init; }
        public float BrakeLine2Pressure { get; init; }
        public float BrakeLine3Pressure { get; init; }
        public float HandBrake { get; init; }
        public float ReleaseRate { get; init; }
        public float RetainerPressureThreshold { get; init; }
        public float AutoCylinderPressure { get; init; }
        public float AuxReservoirPressure { get; init; }
        public float EmergencyReservoirPressure { get; init; }
        public float ControlReservoirPressure { get; init; }
        public float CylinderPressure { get; init; }
        public float VacuumReservoirPressure { get; init; }
        public float FullServicePressure { get; init; }
        public ValveState TripleValveState { get; init; }
        public bool FrontBrakeHoseConnected { get; init; }
        public bool AngleCockAOpen { get; init; }
        public bool AngleCockBOpen { get; init; }
        public bool BleedOffValveOpen { get; init; }
        public ValveState HoldingValveState { get; init; }
        public float CylinderVolume { get; init; }
        public bool BailOffOn { get; init; }
        public float ManualBraking { get; init; }
        // Older manual brake snapshots did not populate the hose, cock, or pipe fields.
        public bool ManualBrakePipeStateSaved { get; init; }
        public float? AirCylinderPressure { get; init; }
        public float? PreviousAirBrakePipePressure { get; init; }
    }
}
