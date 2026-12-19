using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DynamicWeatherPropertyState
    {
        public double Timer { get; init; }
        public float ChangeRate { get; init; }
        public float Value { get; init; }
        public int TransitionTime { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DynamicWeatherSaveState
    {
        public DynamicWeatherPropertyState Overcast { get; init; } = new DynamicWeatherPropertyState();
        public DynamicWeatherPropertyState Fog { get; init; } = new DynamicWeatherPropertyState();
        public DynamicWeatherPropertyState PrecipitationIntensity { get; init; } = new DynamicWeatherPropertyState();
        public DynamicWeatherPropertyState PrecipitationLiquidity { get; init; } = new DynamicWeatherPropertyState();
        public bool FogDistanceIncreasing { get; init; }
        public double StableWeatherTimer { get; init; }
        public double PrecipitationIntensityDelayTimer { get; init; }
    }
}
