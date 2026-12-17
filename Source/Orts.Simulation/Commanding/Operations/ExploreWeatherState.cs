using System;

using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Effective Explore weather, including the values used by adhesion and wind resistance.</summary>
    [MemoryPackable]
    internal readonly partial record struct ExploreWeatherState
    {
        public WeatherType Type { get; init; }
        public float PrecipitationIntensity { get; init; }
        public float FogVisibilityDistance { get; init; }
        public float WindX { get; init; }
        public float WindY { get; init; }
        public float WindDirection { get; init; }
        public float OvercastFactor { get; init; }
        public float PrecipitationLiquidity { get; init; }

        internal static ExploreWeatherState Capture(Simulator simulator) => new ExploreWeatherState
        {
            Type = simulator.WeatherType,
            PrecipitationIntensity = simulator.Weather.PrecipitationIntensity,
            FogVisibilityDistance = simulator.Weather.FogVisibilityDistance,
            WindX = simulator.Weather.WindSpeed.X,
            WindY = simulator.Weather.WindSpeed.Y,
            WindDirection = simulator.Weather.WindDirection,
            OvercastFactor = simulator.Weather.OvercastFactor,
            PrecipitationLiquidity = simulator.Weather.PrecipitationLiquidity,
        };

        internal ExploreWeatherState NormalizePresentation() => this with
        {
            OvercastFactor = UnitPresentationValue(OvercastFactor),
            PrecipitationLiquidity = UnitPresentationValue(PrecipitationLiquidity),
        };

        private static float UnitPresentationValue(float value) => float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;

        internal bool ObservedValuesAreFinite() => Enum.IsDefined(Type)
            && float.IsFinite(PrecipitationIntensity) && float.IsFinite(FogVisibilityDistance)
            && float.IsFinite(WindX) && float.IsFinite(WindY) && float.IsFinite(WindDirection)
            && float.IsFinite(OvercastFactor) && float.IsFinite(PrecipitationLiquidity);

        internal bool Valid() => ObservedValuesAreFinite() && PrecipitationIntensity >= 0 && FogVisibilityDistance >= 0
            && OvercastFactor is >= 0 and <= 1 && PrecipitationLiquidity is >= 0 and <= 1;

        internal void Apply(Simulator simulator)
        {
            simulator.WeatherType = Type;
            simulator.Weather.PrecipitationIntensity = PrecipitationIntensity;
            simulator.Weather.FogVisibilityDistance = FogVisibilityDistance;
            simulator.Weather.WindSpeed = new Vector2(WindX, WindY);
            simulator.Weather.WindDirection = WindDirection;
            simulator.Weather.OvercastFactor = OvercastFactor;
            simulator.Weather.PrecipitationLiquidity = PrecipitationLiquidity;
        }
    }
}