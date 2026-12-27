using System.Collections.Immutable;

using FreeTrainSimulator.Common.Position;

namespace FreeTrainSimulator.Toolbox.PathCharting
{
    /// <summary>A station visit consisting of consecutive same-name platform encounters.</summary>
    public sealed record PathChartStationVisit
    {
        /// <summary>Unmodified source station name.</summary>
        public string StationName { get; init; }

        /// <summary>Midpoint of the traversed group interval, in metres.</summary>
        public double Distance { get; init; }

        /// <summary>Clipped start of the group interval, in metres.</summary>
        public double StartDistance { get; init; }

        /// <summary>Clipped end of the group interval, in metres.</summary>
        public double EndDistance { get; init; }

        /// <summary>Location on the traversal at <see cref="Distance"/>, not an average of platform coordinates.</summary>
        public WorldLocation Location { get; init; }

        /// <summary>Constituent platform occurrences, retained in travel order.</summary>
        public ImmutableArray<PathChartPlatformEncounter> Platforms { get; init; }

        /// <summary>Initializes a station visit.</summary>
        public PathChartStationVisit(string stationName, double distance, double startDistance, double endDistance,
            WorldLocation location, ImmutableArray<PathChartPlatformEncounter> platforms)
        {
            StationName = stationName;
            Distance = distance;
            StartDistance = startDistance;
            EndDistance = endDistance;
            Location = location;
            Platforms = platforms.IsDefault ? ImmutableArray<PathChartPlatformEncounter>.Empty : platforms;
        }
    }
}