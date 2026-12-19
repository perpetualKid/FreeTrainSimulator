using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record WeatherConditionFogSaveState
    {
        public double Time { get; init; }
        public double SetTime { get; init; }
        public double LiftTime { get; init; }
        public float Visibility { get; init; }
        public float Overcast { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record WeatherConditionOvercastSaveState
    {
        public double Time { get; init; }
        public float Overcast { get; init; }
        public float Variation { get; init; }
        public float RateOfChange { get; init; }
        public float Visibility { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record WeatherConditionPrecipitationSaveState
    {
        public double Time { get; init; }
        public WeatherType PrecipitationWeatherType { get; init; }
        public float Densitiy { get; init; }
        public float Variation { get; init; }
        public float RateOfChange { get; init; }
        public float Probability { get; init; }
        public float Spread { get; init; }
        public float VisibilityAtMinDensity { get; init; }
        public float VisibilityAtMaxDensity { get; init; }
        public float OvercastPrecipitationStart { get; init; }
        public float OvercastBuildUp { get; init; }
        public float PrecipitationStartPhase { get; init; }
        public float OvercastDispersion { get; init; }
        public float PrecipitationEndPhase { get; init; }
        public WeatherConditionOvercastSaveState OvercastCondition { get; init; }
    }
}
