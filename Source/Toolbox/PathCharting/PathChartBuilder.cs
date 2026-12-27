using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Toolbox.PathCharting
{
    /// <summary>Extracts placed geometry and source items from the exact resolved main traversal.</summary>
    public static class PathChartBuilder
    {
        private const double DistanceEpsilon = 0.000001;
        private const string MissingGeometry = "The main path contains missing or inconsistent track geometry.";
        private const double MaximumSampleSpacing = 25;
        private const int MaximumSamples = 200000;
        private const string SampleLimit = "The path chart exceeds the supported sample limit.";
        private const string InvalidPlatform = "A platform pair cannot be established on the traversed track.";
        private const string InvalidItem = "A chart item cannot be located unambiguously on its owning track.";
        private const string MissingMilepostMetadata = "Milepost units and direction are not retained in this track model.";
        private const string BranchesExcluded = "Passing branch profiles are not included in the main path chart.";

        /// <summary>
        /// Builds a chart for the complete committed main extent, including a growing draft without an end marker.
        /// Tentative alternatives, unproven spans and disconnected geometry never produce a partial-success prefix.
        /// Only the supplied world's geometry and connector topology are consulted.
        /// </summary>
        public static PathChartProfile Build(PathModel model, PathRouteResolution resolution, TrackWorld world)
        {
            ArgumentNullException.ThrowIfNull(model, nameof(model));
            ArgumentNullException.ThrowIfNull(resolution, nameof(resolution));
            ArgumentNullException.ThrowIfNull(world, nameof(world));

            string reason = PathTraversalBuilder.ResolveMainTraversal(model, resolution, world, out PathTraversal traversal);
            if (reason != null)
                return Unavailable(reason);

            ImmutableArray<SectionTraversal> sections = traversal.Sections;
            if (sections.Sum(section => Math.Ceiling(Math.Abs(section.EndOffset - section.StartOffset) / SampleSpacing(section.Geometry)) + 1) > MaximumSamples)
                return Unavailable(SampleLimit);

            List<string> diagnostics = new List<string>();
            if (model.PathNodes.Any(node => node.NextSidingNode >= 0) || !resolution.PassingRoutes.IsDefaultOrEmpty)
                diagnostics.Add(BranchesExcluded);

            List<PathChartMarker> markers = new List<PathChartMarker>();
            List<PlatformOccurrence> platforms = new List<PlatformOccurrence>();
            ExtractItems(traversal.Nodes, sections, world, markers, platforms, diagnostics);
            markers.Sort((first, second) => first.Distance.CompareTo(second.Distance));
            ImmutableArray<PathChartStationVisit> stations = GroupStations(platforms, sections);
            ImmutableArray<PathChartSample> samples = SampleGeometry(sections, stations, markers, out reason);
            
            return samples.IsDefault
                ? Unavailable(reason)
                : new PathChartProfile(true, string.Empty, samples, stations, markers.ToImmutableArray(), traversal.Length,
                diagnostics.Distinct(StringComparer.Ordinal).ToImmutableArray());
        }

        private static PathChartProfile Unavailable(string reason)
        {
            return new PathChartProfile(false, reason, ImmutableArray<PathChartSample>.Empty,
                ImmutableArray<PathChartStationVisit>.Empty, ImmutableArray<PathChartMarker>.Empty, 0,
                ImmutableArray<string>.Empty);
        }

        private static void ExtractItems(ImmutableArray<NodeTraversal> nodes, ImmutableArray<SectionTraversal> sections, TrackWorld world, List<PathChartMarker> markers, List<PlatformOccurrence> platforms, List<string> diagnostics)
        {
            ILookup<int, Models.Track.TrackItemBase> itemsByNode = world.TrackDatabase.TrackItems.Where(item => item is PlatformTrackItem or SpeedpostTrackItem or MilepostTrackItem).ToLookup(item => item.NodeIndex);

            for (int traversalIndex = 0; traversalIndex < nodes.Length; traversalIndex++)
            {
                NodeTraversal traversal = nodes[traversalIndex];
                foreach (Models.Track.TrackItemBase item in itemsByNode[traversal.Node.NodeIndex])
                {
                    if (!TryItemPosition(item, traversal.Node, world, out double position, out SectionGeometry geometry, out double offset))
                    {
                        diagnostics.Add(InvalidItem);
                        continue;
                    }

                    if (item is PlatformTrackItem platform)
                    {
                        if (platform.LinkedPlatformItem < 0 || platform.LinkedPlatformItem >= world.TrackDatabase.TrackItems.Length || world.TrackDatabase.TrackItems[platform.LinkedPlatformItem] is not PlatformTrackItem other
                            || other.LinkedPlatformItem != platform.TrackItemIndex || platform.TrackItemIndex == other.TrackItemIndex || other.NodeIndex != platform.NodeIndex || string.IsNullOrWhiteSpace(platform.StationName)
                            || !string.Equals(platform.StationName, other.StationName, StringComparison.Ordinal) || !TryItemPosition(other, traversal.Node, world, out double otherPosition, out _, out _))
                        {
                            diagnostics.Add(InvalidPlatform);
                            continue;
                        }

                        if (platform.TrackItemIndex > other.TrackItemIndex)
                            continue;
                        
                        double start = Math.Max(Math.Min(position, otherPosition), Math.Min(traversal.Start, traversal.End));
                        double end = Math.Min(Math.Max(position, otherPosition), Math.Max(traversal.Start, traversal.End));
                        
                        if (end - start <= DistanceEpsilon)
                            continue;
                        
                        double startDistance = traversal.Distance + Math.Abs((traversal.End > traversal.Start ? start : end) - traversal.Start);
                        double endDistance = startDistance + end - start;
                        double midpoint = (startDistance + endDistance) / 2;
                        PathChartPlatformEncounter encounter = new PathChartPlatformEncounter
                        {
                            StationName = platform.StationName,
                            PlatformName = platform.PlatformName,
                            FirstPlatformItemIndex = platform.TrackItemIndex,
                            SecondPlatformItemIndex = other.TrackItemIndex,
                            Distance = midpoint,
                            StartDistance = startDistance,
                            EndDistance = endDistance,
                            Location = LocationAt(sections, midpoint),
                        };
                        platforms.Add(new PlatformOccurrence(encounter, traversal.DirectionSequence, traversal.Node.NodeIndex, traversalIndex));
                        continue;
                    }

                    if (position < Math.Min(traversal.Start, traversal.End) - DistanceEpsilon || position > Math.Max(traversal.Start, traversal.End) + DistanceEpsilon)
                        continue;

                    if (item is MilepostTrackItem)
                    {
                        diagnostics.Add(MissingMilepostMetadata);
                        continue;
                    }

                    SpeedpostTrackItem speedpost = (SpeedpostTrackItem)item;
                    if (!speedpost.SpeedpostType.HasFlag(SpeedpostType.Limit))
                        continue;
                    
                    if (!float.IsFinite(speedpost.Angle) || !float.IsFinite(speedpost.SpeedValue) || speedpost.SpeedValue < 0)
                    {
                        diagnostics.Add(InvalidItem);
                        continue;
                    }

                    // Keep the existing source sign-facing convention, using the placed geometry tangent
                    // rather than assuming the stored section rotation still agrees with its endpoints.
                    Vector3 tangent = TangentAt(geometry, offset);
                    double relativeAngle = Math.Atan2(tangent.X, tangent.Z) + speedpost.Angle - Math.PI / 2 + (traversal.End < traversal.Start ? Math.PI : 0);
                    if (Math.Cos(relativeAngle) <= 0)
                        continue;
                    
                    double distance = traversal.Distance + Math.Abs(position - traversal.Start);
                    markers.Add(new PathChartMarker
                    {
                        Distance = distance,
                        Value = speedpost.SpeedValue,
                        Kind = PathChartMarkerKind.Speedpost,
                        IsMiles = !speedpost.SpeedpostType.HasFlag(SpeedpostType.Metric),
                        Location = LocationAt(sections, distance),
                    });
                }
            }
        }

        private static bool TryItemPosition(Models.Track.TrackItemBase item, VectorNode node, TrackWorld world, out double position, out SectionGeometry selectedGeometry, out double offset)
        {
            position = double.NaN;
            selectedGeometry = null;
            offset = double.NaN;
            List<(double Position, SectionGeometry Geometry, double Offset)> matches = new List<(double, SectionGeometry, double)>();
            double sectionStart = 0;

            for (int index = 0; index < node.VectorSections.Length; index++)
            {
                SectionGeometry geometry = world.SectionGeometry[node.VectorSections[index]];
                double candidateOffset = geometry.DistanceOnSection(item.Location);
                if (double.IsFinite(candidateOffset))
                {
                    double candidatePosition = sectionStart + Math.Clamp(candidateOffset, 0, geometry.Length);
                    if (!matches.Any(match => Math.Abs(match.Position - candidatePosition) <= DistanceEpsilon))
                        matches.Add((candidatePosition, geometry, candidateOffset));
                }
                sectionStart += geometry.Length;
            }

            if (matches.Count > 1)
            {
                if (!float.IsFinite(item.SectionDistance))
                    return false;

                matches.RemoveAll(match => Math.Abs(match.Position - item.SectionDistance) > WorldLocation.ProximityTolerance);
                if (matches.Count > 1)
                {
                    // Retained along-vector distance distinguishes nearby projections at section joins.
                    double closestError = matches.Min(match => Math.Abs(match.Position - item.SectionDistance));
                    matches.RemoveAll(match => Math.Abs(match.Position - item.SectionDistance) > closestError + DistanceEpsilon);
                }
            }
            if (matches.Count != 1)
                return false;
            
            (position, selectedGeometry, offset) = matches[0];
            return true;
        }

        private static ImmutableArray<PathChartStationVisit> GroupStations(List<PlatformOccurrence> occurrences, ImmutableArray<SectionTraversal> sections)
        {
            occurrences.Sort((first, second) =>
            {
                int comparison = first.Platform.StartDistance.CompareTo(second.Platform.StartDistance);
                if (comparison == 0)
                    comparison = first.Platform.EndDistance.CompareTo(second.Platform.EndDistance);
                
                return comparison != 0 ? comparison
                    : first.Platform.FirstPlatformItemIndex.CompareTo(second.Platform.FirstPlatformItemIndex);
            });
            
            ImmutableArray<PathChartStationVisit>.Builder visits = ImmutableArray.CreateBuilder<PathChartStationVisit>();
            int index = 0;
            while (index < occurrences.Count)
            {
                PlatformOccurrence first = occurrences[index++];
                double start = first.Platform.StartDistance;
                double end = first.Platform.EndDistance;
                ImmutableArray<PathChartPlatformEncounter>.Builder platforms = ImmutableArray.CreateBuilder<PathChartPlatformEncounter>();
                platforms.Add(first.Platform);
                Dictionary<int, int> vectorOccurrences = new Dictionary<int, int> { { first.TrackNodeIndex, first.TraversalOccurrenceIndex } };
                while (index < occurrences.Count && occurrences[index].DirectionSequence == first.DirectionSequence && string.Equals(occurrences[index].Platform.StationName, first.Platform.StationName, StringComparison.Ordinal)
                    && !platforms.Any(platform => platform.FirstPlatformItemIndex == occurrences[index].Platform.FirstPlatformItemIndex) && (!vectorOccurrences.TryGetValue(occurrences[index].TrackNodeIndex, out int occurrenceIndex)
                        || occurrenceIndex == occurrences[index].TraversalOccurrenceIndex))
                {
                    vectorOccurrences[occurrences[index].TrackNodeIndex] = occurrences[index].TraversalOccurrenceIndex;
                    PathChartPlatformEncounter next = occurrences[index++].Platform;
                    platforms.Add(next);
                    end = Math.Max(end, next.EndDistance);
                }
                double midpoint = (start + end) / 2;
                visits.Add(new PathChartStationVisit(first.Platform.StationName, midpoint, start, end, LocationAt(sections, midpoint), platforms.ToImmutable()));
            }
            return visits.ToImmutable();
        }

        private static ImmutableArray<PathChartSample> SampleGeometry(ImmutableArray<SectionTraversal> sections, ImmutableArray<PathChartStationVisit> stations, List<PathChartMarker> markers, out string reason)
        {
            reason = SampleLimit;
            SortedSet<double> exactDistances = new SortedSet<double>();
            foreach (PathChartMarker marker in markers)
                exactDistances.Add(marker.Distance);

            foreach (PathChartStationVisit station in stations)
            {
                exactDistances.Add(station.StartDistance);
                exactDistances.Add(station.Distance);
                exactDistances.Add(station.EndDistance);
                foreach (PathChartPlatformEncounter platform in station.Platforms)
                {
                    exactDistances.Add(platform.StartDistance);
                    exactDistances.Add(platform.Distance);
                    exactDistances.Add(platform.EndDistance);
                }
            }
            
            ImmutableArray<PathChartSample>.Builder samples = ImmutableArray.CreateBuilder<PathChartSample>();
            foreach (SectionTraversal section in sections)
            {
                double length = Math.Abs(section.EndOffset - section.StartOffset);
                double spacing = SampleSpacing(section.Geometry);
                double intervals = Math.Ceiling(length / spacing);

                if (!double.IsFinite(intervals) || intervals + samples.Count + 1 > MaximumSamples)
                    return default(ImmutableArray<PathChartSample>);
                
                SortedSet<double> distances = new SortedSet<double>();
                
                for (int index = 0; index <= (int)intervals; index++)
                    distances.Add(section.Distance + length * index / intervals);
                
                distances.UnionWith(exactDistances.GetViewBetween(section.Distance, section.Distance + length));
                
                if (samples.Count + distances.Count > MaximumSamples)
                    return default(ImmutableArray<PathChartSample>);
                
                foreach (double distance in distances)
                {
                    double offset = section.StartOffset + Math.Sign(section.EndOffset - section.StartOffset) * (distance - section.Distance);
                    WorldLocation location = PathTraversalBuilder.LocationOnSection(section.Geometry, offset);
                    Vector3 tangent = TangentAt(section.Geometry, offset) * Math.Sign(section.EndOffset - section.StartOffset);
                    double horizontal = Math.Sqrt((tangent.X * tangent.X) + (tangent.Z * tangent.Z));
                    
                    if (!float.IsFinite(location.Location.X) || !float.IsFinite(location.Location.Y) || !float.IsFinite(location.Location.Z) || horizontal <= DistanceEpsilon)
                    {
                        reason = MissingGeometry;
                        return default(ImmutableArray<PathChartSample>);
                    }
                    
                    double grade = 100 * tangent.Y / horizontal;
                    double curvature = section.Geometry.Curved
                        ? Math.Sign(section.Geometry.ArcAngle) * Math.Sign(section.EndOffset - section.StartOffset) * 1000 / section.Geometry.Radius
                        : 0;
                    PathChartSample sample = new PathChartSample
                    {
                        Distance = distance,
                        Elevation = location.Location.Y,
                        GradePercent = grade,
                        CurvaturePerKilometre = curvature,
                        Location = location,
                    };
                    // Keep both one-sided values at a grade/curvature boundary; remove identical boundary copies only.
                    if (samples.Count == 0 || samples[^1] != sample)
                        samples.Add(sample);
                }
            }
            return samples.ToImmutable();
        }

        private static double SampleSpacing(SectionGeometry geometry)
        {
            return geometry.Curved ? Math.Min(MaximumSampleSpacing, geometry.Radius * Math.PI / 180)
                : MaximumSampleSpacing;
        }

        private static Vector3 TangentAt(SectionGeometry geometry, double offset)
        {
            VectorSectionNode section = geometry.Node.VectorSections[geometry.SectionIndex];
            Vector3 tangent;
            
            if (geometry.Curved)
            {
                double angle = offset / geometry.Radius;
                tangent = geometry.U * (float)-Math.Sin(angle) + geometry.V * (float)Math.Cos(angle);
            }
            else
            {
                tangent = WorldLocation.GetDistanceVector(section.Location, section.EndLocation);
            }

            if (PathTraversalBuilder.UsesRetainedPitch(section))
                tangent.Y = (float)(-Math.Tan(section.Direction.X) * (tangent.X * Math.Sin(section.Direction.Y) + tangent.Z * Math.Cos(section.Direction.Y)));
            return tangent;
        }

        private static WorldLocation LocationAt(ImmutableArray<SectionTraversal> sections, double distance)
        {
            int lower = 0;
            int upper = sections.Length - 1;
            while (lower < upper)
            {
                int middle = lower + (upper - lower) / 2;
                SectionTraversal section = sections[middle];
                double length = Math.Abs(section.EndOffset - section.StartOffset);
                if (distance <= section.Distance + length + DistanceEpsilon)
                    upper = middle;
                else
                    lower = middle + 1;
            }
            SectionTraversal selected = sections[lower];
            return PathTraversalBuilder.LocationOnSection(selected.Geometry, selected.StartOffset
                + Math.Sign(selected.EndOffset - selected.StartOffset) * (distance - selected.Distance));
        }

        private readonly record struct PlatformOccurrence
        {
            /// <summary>The constituent clipped platform encounter.</summary>
            public PathChartPlatformEncounter Platform { get; init; }
            /// <summary>Traversal sequence separated by reversals.</summary>
            public int DirectionSequence { get; init; }
            /// <summary>Vector identity used to distinguish physical return visits.</summary>
            public int TrackNodeIndex { get; init; }
            /// <summary>Physical vector traversal occurrence, shared only by uninterrupted merged fragments.</summary>
            public int TraversalOccurrenceIndex { get; init; }

            public PlatformOccurrence(PathChartPlatformEncounter platform, int directionSequence, int trackNodeIndex, int traversalOccurrenceIndex)
            {
                Platform = platform;
                DirectionSequence = directionSequence;
                TrackNodeIndex = trackNodeIndex;
                TraversalOccurrenceIndex = traversalOccurrenceIndex;
            }
        }
    }
}