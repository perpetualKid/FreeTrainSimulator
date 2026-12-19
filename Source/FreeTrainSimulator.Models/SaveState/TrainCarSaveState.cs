using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrainCarSaveState
    {
        // TrainCar properties
        public int UId { get; init; }
        public bool Flipped { get; init; }
        public string CarId { get; init; }
        public float MotiveForce { get; init; }
        public float FrictionForce { get; init; }
        public float Speed { get; init; }
        public float CouplerSlack { get; init; }
        public HeadLightState HeadLightState { get; init; }
        public string OriginalConsist { get; init; }
        public float PreviousTiltingZRot { get; init; }
        public bool BrakesStuck { get; init; }
        public bool CarHeatingInitialized { get; init; }
        public double SteamHoseLeakRateRandom { get; init; }
        public double CurrentCompartmentHeat { get; init; }
        public double SteamHeatMainPipeSteamPressure { get; init; }
        public bool CompartmentHeaterOn { get; init; }
        public BrakeSystemSaveState BrakeSystemSaveState { get; init; }
        // Wagon properties
        public WagonSaveState WagonSaveState { get; init; }
        // EoT
        public EndOfTrainSaveState EndOfTrainSaveState { get; init; }
        // Locomotive
        public LocomotiveSaveState LocomotiveSaveState { get; init; }
        /// <summary>Cached absolute speed consumed by traction before the next car update.</summary>
        public float? CachedAbsoluteSpeed { get; init; }
    }
}
