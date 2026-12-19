using System.Collections.Immutable;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record WagonSaveState
    {
        public string WagonFile { get; init; }
        public Vector3 SoundValues { get; init; }
        public ImmutableArray<PantographSaveState> PantographSaveStates { get; init; }
        public ImmutableArray<DoorSaveState> DoorSaveStates { get; init; }
        public ImmutableArray<CouplerSaveState> CouplerSaveStates { get; init; }
        public float Friction { get; init; }
        public float DavisA { get; init; }
        public float DavisB { get; init; }
        public float DavisC { get; init; }
        public float StandstillFriction { get; init; }
        public float MergeSpeedFriction { get; init; }
        public bool BelowMergeSpeed { get; init; }
        public float Mass { get; init; }
        public float MaxBrakeForce { get; init; }
        public float MaxHandbrakeForce { get; init; }
        public double CurrentSteamHeatBoilerFuelCapacity { get; init; }
        public double CurrentCarSteamHeatBoilerWaterCapacity { get; init; }
        public double CarInsideTemp { get; init; }
        public bool WheelBrakeSlideProtectionActive { get; init; }
        public double WheelBrakeSlideProtectionTimer { get; init; }
        public float DerailClimbDistance { get; init; }
        public bool DerailPossible { get; init; }
        public bool DerailExpected { get; init; }
        public double DerailElapsedTime { get; init; }
        public PowerSupplySaveState PowerSupplySaveStates { get; init; }
        public FreightAnimationsSetSaveState FreightAnimationsSaveState { get; init; }
        public ControllerSaveState WeightControllerSaveState { get; init; }
        public bool BrakeSystemConvertedForSimplifiedControls { get; init; }

    }
}
