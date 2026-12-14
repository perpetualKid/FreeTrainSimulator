using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class SteamGearingSaveState
    {
        public float GearRatio { get; init; }
        public float MotiveForceGearRatio { get; init; }
        public float MaxSpeedMpH { get; init; }
        public float DisplayMaxSpeedMpH { get; init; }
        public float MaxTractiveEffortLbf { get; init; }
        public float MaxIndicatedHorsePower { get; init; }
        public bool BoilerLimited { get; init; }
        public float DavisA { get; init; }
        public float EngagedDavisA { get; init; }
        public float NeutralDavisA { get; init; }
        public float MaxBoilerOutputHorsePower { get; init; }
        public float ConfiguredMaxIndicatedHorsePower { get; init; }
    }
}