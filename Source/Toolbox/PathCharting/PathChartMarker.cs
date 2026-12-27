using FreeTrainSimulator.Common.Position;

namespace FreeTrainSimulator.Toolbox.PathCharting
{
    /// <summary>A numeric marker encountered on the selected physical main traversal.</summary>
    public readonly record struct PathChartMarker
    {
        /// <summary>Cumulative travel distance in metres.</summary>
        public required double Distance { get; init; }

        /// <summary>Unconverted source value: km/h or mph for speed, kilometres or miles for distance.</summary>
        public required double Value { get; init; }

        /// <summary>Source marker category.</summary>
        public required PathChartMarkerKind Kind { get; init; }

        /// <summary>Whether the source value is mph or miles, rather than km/h or kilometres.</summary>
        public required bool IsMiles { get; init; }

        /// <summary>Location on the selected section geometry.</summary>
        public required WorldLocation Location { get; init; }
    }
}