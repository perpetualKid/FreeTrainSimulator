using System.Collections.Immutable;

namespace FreeTrainSimulator.Toolbox.PathCharting
{
    /// <summary>An immutable chart of the committed, resolved main traversal, in travel order.</summary>
    public sealed record PathChartProfile
    {
        /// <summary>Whether the entire authored main extent has proven physical geometry.</summary>
        public bool IsAvailable { get; init; }

        /// <summary>Stable English diagnostic template when unavailable; otherwise empty.</summary>
        public string UnavailableReason { get; init; }

        /// <summary>Geometry samples, including section boundaries and exact chart item distances.</summary>
        public ImmutableArray<PathChartSample> Samples { get; init; }

        /// <summary>Consecutive station encounters grouped in interval-start order without global name deduplication.</summary>
        /// <remarks>Overlapping intervals need not have increasing <see cref="PathChartStationVisit.Distance"/> midpoints.</remarks>
        public ImmutableArray<PathChartStationVisit> Stations { get; init; }

        /// <summary>Directional source markers, not a train operating-speed envelope.</summary>
        public ImmutableArray<PathChartMarker> Markers { get; init; }

        /// <summary>Length of this main traversal in metres, including repeated sections.</summary>
        public double Length { get; init; }

        /// <summary>Stable English warning templates for items or branches excluded from the chart.</summary>
        public ImmutableArray<string> Diagnostics { get; init; }

        /// <summary>Initializes a chart result with immutable collections.</summary>
        public PathChartProfile(bool isAvailable, string unavailableReason, ImmutableArray<PathChartSample> samples, ImmutableArray<PathChartStationVisit> stations, ImmutableArray<PathChartMarker> markers, double length, ImmutableArray<string> diagnostics)
        {
            IsAvailable = isAvailable;
            UnavailableReason = unavailableReason ?? string.Empty;
            Samples = samples.IsDefault ? ImmutableArray<PathChartSample>.Empty : samples;
            Stations = stations.IsDefault ? ImmutableArray<PathChartStationVisit>.Empty : stations;
            Markers = markers.IsDefault ? ImmutableArray<PathChartMarker>.Empty : markers;
            Length = length;
            Diagnostics = diagnostics.IsDefault ? ImmutableArray<string>.Empty : diagnostics;
        }
    }
}