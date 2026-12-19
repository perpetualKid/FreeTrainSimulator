using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Captured viewer weather and its optional dynamic or scripted state.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record WeatherSaveState
    {
        public WeatherType WeatherType { get; init; }
        public bool RandomizeWeather { get; init; }
        public float FogVisibilityDistance { get; init; }
        public float OvercastFactor { get; init; }
        public float PrecipitationIntensity { get; init; }
        public float PrecipitationLiquidity { get; init; }
        public float WindDirection { get; init; }
        public Vector2 WindSpeed { get; init; }
        public DynamicWeatherSaveState DynamicWeather { get; init; }
        public AutomaticWeatherSaveState AutomaticWeather { get; init; }
    }
}
