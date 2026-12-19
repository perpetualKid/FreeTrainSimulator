using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record LocomotiveSaveState
    {
        public bool Bell { get; init; }
        public bool Sander { get; init; }
        public bool Wiper { get; init; }
        public bool VacuumExhauster { get; init; }
        public double OdometerResetPosition { get; init; }
        public bool OdometerCountingForward { get; init; }
        public bool OdometerCountingUp { get; init; }
        public bool OdometerVisible { get; init; }
        public float MainReservoirPressure { get; init; }
        public bool CompressorActive { get; init; }
        public float VacuumMainReservoirVacuum { get; init; }
        public bool VacuumExhausterActive { get; init; }
        public float TrainBrakePipeLeak { get; init; }
        public float AverageForce { get; init; }
        public float AxleSpeed { get; init; }
        public bool CabLight { get; init; }
        public bool RearCab { get; init; }
        public float PowerReduction { get; init; }
        public bool ScoopBroken { get; init; }
        public bool WaterScoopDown { get; init; }
        public float CurrentTrackSandBoxCapacity { get; init; }
        public double AdhesionFilter { get; init; }
        public bool GenericItem1 { get; init; }
        public bool GenericItem2 { get; init; }
        public double CalculatedCarHeaterSteamUsage { get; init; }
        public RemoteControlGroup RemoteControlGroup { get; init; }
        public int DistributedPowerUnitId { get; init; }
        public int PreviousGearBoxNotch { get; init; }
        public int PreviousChangedGearBoxNotch { get; init; }
        public double CurrentLocomotiveSteamHeatBoilerWaterCapacity { get; init; }
        public ControllerSaveState ThrottleController { get; init; }
        public ControllerSaveState TrainBrakeController { get; init; }
        public ControllerSaveState EngineBrakeController { get; init; }
        public ControllerSaveState BrakemanBrakeController { get; init; }
        public ControllerSaveState DynamicBrakeController { get; init; }
        public ControllerSaveState SteamHeatController { get; init; }
        public ScriptedTrainControlSystemSaveState TrainControlSystemSaveState { get; init; }
        public TrainAxleSaveState AxleSaveState { get; init; }
        public CruiseControlSaveState CruiseControlSaveState { get; init; }
        public PowerSupplySaveState PowerSupplySaveState { get; init; }
        // Control Trailer
        public ControlTrailerSaveState ControlTrailerSaveState { get; init; }
        public DieselLocomotiveSaveState DieselLocomotiveSaveState { get; init; }
        public SteamLocomotiveSaveState SteamLocomotiveSaveState { get; init; }
        public bool ManualBell { get; init; }
        public SoundState? BellState { get; init; }
        /// <summary>Gets the driver emergency button latch, independently of controller emergency demand.</summary>
        public bool EmergencyPushButtonLatched { get; init; }
        /// <summary>Local throttle at the snapshot boundary, independent of the train MU line. Absent in older snapshots.</summary>
        public float? LocalThrottlePercent { get; init; }
        public bool? CombinedDynamicBrakeEngaged { get; init; }
        public double CombinedDynamicBrakeCommandStartTime { get; init; }
        public double CombinedDynamicBrakeControllerStartTime { get; init; }
        public float CombinedLocalDynamicBrakePercent { get; init; }
        public float CombinedDynamicBrakeForce { get; init; }
        public TrainCategory SelectedTrainType { get; init; }
        public CabSpringReturnSaveState CabSpringReturn { get; init; }
    }
}
