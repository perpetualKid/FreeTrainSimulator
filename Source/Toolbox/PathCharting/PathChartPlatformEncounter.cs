using FreeTrainSimulator.Common.Position;

namespace FreeTrainSimulator.Toolbox.PathCharting
{
    /// <summary>One proven, clipped traversal of a reciprocal platform pair.</summary>
    public readonly record struct PathChartPlatformEncounter
    {
        /// <summary>Source station name.</summary>
        public required string StationName { get; init; }

        /// <summary>Source platform name.</summary>
        public required string PlatformName { get; init; }

        /// <summary>Lower source endpoint item index, preserving pair identity across repeated visits.</summary>
        public required int FirstPlatformItemIndex { get; init; }

        /// <summary>Other source endpoint item index.</summary>
        public required int SecondPlatformItemIndex { get; init; }

        /// <summary>Midpoint of the traversed platform interval, in metres.</summary>
        public required double Distance { get; init; }

        /// <summary>Clipped interval start, in metres.</summary>
        public required double StartDistance { get; init; }

        /// <summary>Clipped interval end, in metres.</summary>
        public required double EndDistance { get; init; }

        /// <summary>Location on the traversal at the interval midpoint.</summary>
        public required WorldLocation Location { get; init; }
    }
}