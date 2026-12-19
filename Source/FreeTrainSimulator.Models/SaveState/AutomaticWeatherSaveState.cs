using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record AutomaticWeatherSaveState
    {
        // Default arrays preserve the null encoding used for absent condition groups.
        public ImmutableArray<WeatherConditionFogSaveState> FogConditions { get; init; }
        public ImmutableArray<WeatherConditionOvercastSaveState> OvercastConditions { get; init; }
        public ImmutableArray<WeatherConditionPrecipitationSaveState> PrecipitationConditions { get; init; }
        public int ActiveIndex { get; init; }
        public double NextChangeTime { get; init; }
        // fog
        public float ActualVisibility { get; init; }
        public float LastVisibility { get; init; }
        public float FogChangeRate { get; init; }
        public double FogLiftTime { get; init; }
        // precipitation
        public WeatherType PrecipitationWeatherType { get; init; }
        public float PrecipitationTotalDuration { get; init; }
        public int PrecipitationTotalSpread { get; init; }
        public float PrecipitationActualRate { get; init; }
        public float PrecipitationRequiredRate { get; init; }
        public float PrecipitationRateOfChange { get; init; }
        public float PrecipitationEndSpell { get; init; }
        public float PrecipitationNextSpell { get; init; }
        public float PrecipitationStartRate { get; init; }
        public float PrecipitationEndRate { get; init; }
        // cloud
        public float OvercastCloudCover { get; init; }
        public float OvercastCloudRateOfChange { get; init; }
    }
}
