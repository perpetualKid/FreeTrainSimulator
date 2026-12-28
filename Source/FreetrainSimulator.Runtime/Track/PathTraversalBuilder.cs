using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Track;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Runtime.Track
{
    /// <summary>Materializes a resolved main path as ordered intervals of placed rail geometry.</summary>
    public static partial class PathTraversalBuilder
    {
        private const double DistanceEpsilon = 0.000001;
        private const string NoMainTraversal = "The path has no resolved main traversal.";
        private const string InvalidMainTopology = "The authored main path topology is not proven.";
        private const string StaleResolution = "The path resolution does not match the authored main path.";
        private const string UnresolvedMainSpan = "The main path contains an unresolved or ambiguous span.";
        private const string MissingGeometry = "The main path contains missing or inconsistent track geometry.";
        private const string UnprovenConnector = "The selected main path connector cannot be established.";

        /// <summary>Returns a diagnostic on failure, or the exact oriented main path intervals on success.</summary>
        public static string ResolveMainSections(PathModel model, PathRouteResolution resolution, TrackWorld world, out ImmutableArray<PathSectionInterval> intervals)
        {
            ArgumentNullException.ThrowIfNull(model, nameof(model));
            ArgumentNullException.ThrowIfNull(resolution, nameof(resolution));
            ArgumentNullException.ThrowIfNull(world, nameof(world));

            List<SectionTraversal> sections = new List<SectionTraversal>();
            string reason = BuildMainTraversals(model, resolution, world, sections, new List<NodeTraversal>(), out _);
            intervals = ImmutableArray<PathSectionInterval>.Empty;
            if (reason != null)
                return reason;

            // Movement by intervals bypasses the traveller's junction crossing check.
            TrackDatabase database = world.TrackDatabase;
            foreach (TrackRouteTraversal crossing in resolution.MainRoute.Spans.SelectMany(span => span.Candidates[0].PhysicalTraversals))
            {
                if (database.TrackNodes[crossing.FromNodeIndex] is not JunctionNode || database.TrackNodes[crossing.ToNodeIndex] is not VectorNode)
                    continue;
                TrackNodeConnector exit = database.TrackNodeConnectors[crossing.FromNodeIndex].TrackNodeConnectors[crossing.FromConnectorIndex];
                int entryPin = exit.Direction == TrackDirection.Reverse ? 0 : 1;
                if (database.TrackNodeConnectors[crossing.ToNodeIndex].TrackNodeConnectors[entryPin].Link != crossing.FromNodeIndex)
                    return UnprovenConnector;
            }
            intervals = sections.Select(section => new PathSectionInterval
            {
                NodeIndex = section.Geometry.Node.NodeIndex,
                SectionIndex = section.Geometry.SectionIndex,
                StartOffset = section.StartOffset,
                EndOffset = section.EndOffset,
            }).ToImmutableArray();
            return null;
        }

        /// <summary>Returns a diagnostic on failure, or the immutable physical main traversal on success.</summary>
        public static string ResolveMainTraversal(PathModel model, PathRouteResolution resolution, TrackWorld world, out PathTraversal traversal)
        {
            List<SectionTraversal> sections = new List<SectionTraversal>();
            List<NodeTraversal> nodes = new List<NodeTraversal>();
            string reason = BuildMainTraversals(model, resolution, world, sections, nodes, out double length);
            traversal = reason == null ? new PathTraversal(sections.ToImmutableArray(), nodes.ToImmutableArray(), length) : null;
            return reason;
        }

        private static string BuildMainTraversals(PathModel model, PathRouteResolution resolution, TrackWorld world,
            List<SectionTraversal> sections, List<NodeTraversal> nodes, out double length)
        {
            length = 0;
            if (model == null || resolution?.MainRoute == null || world?.TrackDatabase == null || model.PathNodes.IsDefaultOrEmpty || resolution.MainRoute.Spans.IsDefaultOrEmpty)
                return NoMainTraversal;

            string reason = ValidateMainTopology(model, resolution);
            if (reason != null)
                return reason;

            int directionSequence = 0;
            foreach (ResolvedPathSpan span in resolution.MainRoute.Spans)
            {
                if (model.PathNodes[span.FromNodeIndex].NodeType.Includes(PathNodeType.Reversal))
                    directionSequence++;

                reason = AppendSpan(span, resolution.AuthoredNodeAnchors, world, sections, nodes, directionSequence, ref length);
                if (reason != null)
                    return reason;
            }

            return sections.Count == 0 || length <= DistanceEpsilon ? NoMainTraversal : null;
        }

        private static string ValidateMainTopology(PathModel model, PathRouteResolution resolution)
        {
            ResolvedPathRoute main = resolution.MainRoute;

            if (main.BranchKind != PathRouteBranchKind.Main || main.StartNodeIndex < 0 || main.StartNodeIndex >= model.PathNodes.Length || !model.PathNodes[main.StartNodeIndex].NodeType.Includes(PathNodeType.Start))
                return InvalidMainTopology;
            if (resolution.AuthoredNodeAnchors.IsDefault || resolution.AuthoredNodeAnchors.Length != model.PathNodes.Length)
                return StaleResolution;

            HashSet<int> visited = new HashSet<int>();
            int current = main.StartNodeIndex;
            int spanIndex = 0;

            while (current >= 0 && current < model.PathNodes.Length && visited.Add(current))
            {
                PathNode node = model.PathNodes[current];
                PathRouteAnchor anchor = resolution.AuthoredNodeAnchors[current];

                if (anchor == null || anchor.AuthoredNodeIndex != current || anchor.Location != node.Location || anchor.NodeType != node.NodeType)
                    return StaleResolution;

                if (!anchor.HasTrackAnchor)
                    return MissingGeometry;

                if (resolution.Diagnostics.Any(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.AmbiguousAnchor && diagnostic.NodeIndex == current && node.NodeIndex != anchor.TrackNodeIndex))
                    return UnresolvedMainSpan;

                int next = node.NextMainNode;
                if (next == -1)
                {
                    return spanIndex != main.Spans.Length || main.EndNodeIndex != current
                        ? StaleResolution : resolution.Diagnostics.Any(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.MainRouteDoesNotReachEnd)
                        ? InvalidMainTopology : null;
                }
                if (next < 0 || next >= model.PathNodes.Length || visited.Contains(next) || node.NodeType.Includes(PathNodeType.End))
                    return InvalidMainTopology;

                if (spanIndex >= main.Spans.Length)
                    return StaleResolution;

                ResolvedPathSpan span = main.Spans[spanIndex++];

                if (span.FromNodeIndex != current || span.ToNodeIndex != next)
                    return StaleResolution;

                if (span.Status != PathRouteSpanStatus.Resolved || span.Candidates.IsDefault || span.Candidates.Length != 1)
                    return UnresolvedMainSpan;
                current = next;
            }
            return InvalidMainTopology;
        }

        private static string AppendSpan(ResolvedPathSpan span, ImmutableArray<PathRouteAnchor> anchors, TrackWorld world, List<SectionTraversal> sections, List<NodeTraversal> nodes, int directionSequence, ref double distance)
        {
            ResolvedRouteCandidate candidate = span.Candidates[0];
            ImmutableArray<int> route = candidate.RouteNodeIndexes;
            ImmutableArray<TrackRouteTraversal> traversals = candidate.PhysicalTraversals;
            PathRouteAnchor from = anchors[span.FromNodeIndex];
            PathRouteAnchor to = anchors[span.ToNodeIndex];

            if (route.IsDefaultOrEmpty || traversals.IsDefault || traversals.Length != route.Length - 1 || route[0] != from.TrackNodeIndex || route[^1] != to.TrackNodeIndex)
                return UnprovenConnector;

            int incoming = -1;
            WorldLocation? previousBoundary = null;
            for (int index = 0; index < route.Length; index++)
            {
                int nodeIndex = route[index];

                if (nodeIndex < 0 || nodeIndex >= world.TrackDatabase.TrackNodes.Length || world.TrackDatabase.TrackNodes[nodeIndex] == null)
                    return MissingGeometry;

                TrackNodeBase node = world.TrackDatabase.TrackNodes[nodeIndex];
                int outgoing = -1;
                int nextIncoming = -1;

                if (index < traversals.Length)
                {
                    TrackRouteTraversal traversal = traversals[index];
                    if (traversal.FromNodeIndex != nodeIndex || traversal.ToNodeIndex != route[index + 1] || !TryReciprocalConnector(world.TrackDatabase, traversal, out nextIncoming))
                        return UnprovenConnector;
                    outgoing = traversal.FromConnectorIndex;
                }

                WorldLocation start;
                WorldLocation end;
                if (node is VectorNode vector)
                {
                    if (vector.VectorSections.IsDefaultOrEmpty || incoming > 1 || outgoing > 1)
                        return MissingGeometry;

                    int firstSectionIndex = 0;
                    int lastSectionIndex = vector.VectorSections.Length - 1;

                    if (route.Length == 1)
                    {
                        firstSectionIndex = Math.Min(from.TrackVectorSectionIndex, to.TrackVectorSectionIndex);
                        lastSectionIndex = Math.Max(from.TrackVectorSectionIndex, to.TrackVectorSectionIndex);
                    }
                    else if (index == 0)
                    {
                        if (outgoing == 0)
                            lastSectionIndex = from.TrackVectorSectionIndex;
                        else
                            firstSectionIndex = from.TrackVectorSectionIndex;
                    }
                    else if (index == route.Length - 1)
                    {
                        if (incoming == 0)
                            lastSectionIndex = to.TrackVectorSectionIndex;
                        else
                            firstSectionIndex = to.TrackVectorSectionIndex;
                    }

                    if (firstSectionIndex < 0 || firstSectionIndex > lastSectionIndex || lastSectionIndex >= vector.VectorSections.Length)
                        return MissingGeometry;

                    double nodeLength = 0;
                    WorldLocation? previousSectionEnd = null;
                    // Prefix lengths locate anchors; continuity checks apply only to traversed sections.
                    for (int sectionIndex = 0; sectionIndex <= lastSectionIndex; sectionIndex++)
                    {
                        if (!world.SectionGeometry.TryGetValue(vector.VectorSections[sectionIndex], out SectionGeometry geometry)
                            || !ReferenceEquals(geometry.Node, vector) || !double.IsFinite(geometry.Length) || geometry.Length <= DistanceEpsilon)
                            return MissingGeometry;
                        if (sectionIndex >= firstSectionIndex)
                        {
                            if (!HasUsableGeometry(geometry) || (previousSectionEnd.HasValue
                                && WorldLocation.GetDistanceSquared(previousSectionEnd.Value, LocationOnSection(geometry, 0)) > WorldLocation.ProximityTolerance))
                                return MissingGeometry;
                            previousSectionEnd = LocationOnSection(geometry, geometry.Length);
                        }
                        nodeLength += geometry.Length;
                    }
                    double startPosition = index == 0 ? AnchorPosition(from, vector, world)
                        : incoming == 0 ? 0 : nodeLength;
                    double endPosition = index == route.Length - 1 ? AnchorPosition(to, vector, world)
                        : outgoing == 0 ? 0 : nodeLength;

                    if (!double.IsFinite(startPosition) || !double.IsFinite(endPosition) || (index > 0 && incoming < 0) || (index < route.Length - 1 && outgoing < 0))
                        return MissingGeometry;

                    if (index > 0 && index < route.Length - 1 && incoming == outgoing)
                        return UnprovenConnector;

                    start = LocationOnNode(vector, startPosition, firstSectionIndex, world);
                    end = LocationOnNode(vector, endPosition, firstSectionIndex, world);

                    if (sections.Count > 0 && WorldLocation.GetDistanceSquared(LocationOnSection(sections[^1].Geometry, sections[^1].EndOffset), start) > WorldLocation.ProximityTolerance)
                        return MissingGeometry;

                    AppendVector(vector, startPosition, endPosition, lastSectionIndex, nodeLength, world, sections,
                        nodes, directionSequence, ref distance);
                }
                else
                {
                    start = node.Location;
                    end = start;

                    if ((index == 0 && WorldLocation.GetDistanceSquared(from.Location, start) > WorldLocation.ProximityTolerance)
                        || (index == route.Length - 1 && WorldLocation.GetDistanceSquared(to.Location, end) > WorldLocation.ProximityTolerance))
                        return MissingGeometry;

                    if (index > 0 && index < route.Length - 1)
                    {
                        ImmutableArray<TrackNodeConnector> pins = world.TrackDatabase.TrackNodeConnectors[nodeIndex].TrackNodeConnectors;
                        if (incoming == outgoing || (node is JunctionNode && pins.Any(pin => pin.ConnectorType == ConnectorType.InPin)
                            && pins.Any(pin => pin.ConnectorType == ConnectorType.OutPin) && pins[incoming].ConnectorType == pins[outgoing].ConnectorType))
                            return UnprovenConnector;
                    }
                }

                if (previousBoundary.HasValue && WorldLocation.GetDistanceSquared(previousBoundary.Value, start) > WorldLocation.ProximityTolerance)
                    return MissingGeometry;

                previousBoundary = end;
                incoming = nextIncoming;
            }
            return null;
        }

        private static bool TryReciprocalConnector(TrackDatabase database, TrackRouteTraversal traversal, out int reciprocal)
        {
            reciprocal = -1;
            if (traversal.FromNodeIndex < 0 || traversal.ToNodeIndex < 0
                || traversal.FromNodeIndex >= database.TrackNodeConnectors.Length
                || traversal.ToNodeIndex >= database.TrackNodeConnectors.Length
                || database.TrackNodeConnectors[traversal.FromNodeIndex] == null
                || database.TrackNodeConnectors[traversal.ToNodeIndex] == null)
                return false;
            ImmutableArray<TrackNodeConnector> source = database.TrackNodeConnectors[traversal.FromNodeIndex].TrackNodeConnectors;
            ImmutableArray<TrackNodeConnector> target = database.TrackNodeConnectors[traversal.ToNodeIndex].TrackNodeConnectors;

            if (source.IsDefaultOrEmpty || target.IsDefaultOrEmpty || traversal.FromConnectorIndex < 0
                || traversal.FromConnectorIndex >= source.Length || source[traversal.FromConnectorIndex] == null
                || source[traversal.FromConnectorIndex].Link != traversal.ToNodeIndex)
                return false;

            // Match the resolver's ordinal reciprocal pairing, not the first pin with the same linked node.
            int ordinal = source.Take(traversal.FromConnectorIndex).Count(pin => pin.Link == traversal.ToNodeIndex);
            for (int index = 0; index < target.Length; index++)
            {
                if (target[index].Link != traversal.FromNodeIndex)
                    continue;

                if (ordinal-- == 0)
                {
                    reciprocal = index;
                    return true;
                }
            }
            return false;
        }

        private static bool HasUsableGeometry(SectionGeometry geometry)
        {
            if (!geometry.HasGeometry || !double.IsFinite(geometry.Length) || geometry.Length <= DistanceEpsilon
                || (geometry.Curved && (!double.IsFinite(geometry.Radius) || geometry.Radius <= 0
                    || !double.IsFinite(geometry.ArcAngle) || Math.Abs(geometry.ArcAngle) <= DistanceEpsilon)))
                return false;

            VectorSectionNode section = geometry.Node.VectorSections[geometry.SectionIndex];
            return IsFinite(geometry.LocationAt(0)) && IsFinite(geometry.LocationAt(geometry.Length))
                && IsFinite(LocationOnSection(geometry, 0)) && IsFinite(LocationOnSection(geometry, geometry.Length))
                && WorldLocation.GetDistanceSquared(section.Location, geometry.LocationAt(0)) <= WorldLocation.ProximityTolerance
                && WorldLocation.GetDistanceSquared(section.EndLocation, geometry.LocationAt(geometry.Length)) <= WorldLocation.ProximityTolerance;
        }

        private static bool IsFinite(WorldLocation location)
        {
            return float.IsFinite(location.Location.X) && float.IsFinite(location.Location.Y) && float.IsFinite(location.Location.Z);
        }

        private static double AnchorPosition(PathRouteAnchor anchor, VectorNode node, TrackWorld world)
        {
            if (anchor.TrackVectorSectionIndex < 0 || anchor.TrackVectorSectionIndex >= node.VectorSections.Length)
                return double.NaN;

            SectionGeometry geometry = world.SectionGeometry[node.VectorSections[anchor.TrackVectorSectionIndex]];
            double offset = geometry.DistanceOnSection(anchor.Location);
            return !double.IsFinite(offset) ? double.NaN : world.SectionOffset(node, anchor.TrackVectorSectionIndex) + Math.Clamp(offset, 0, geometry.Length);
        }

        private static WorldLocation LocationOnNode(VectorNode node, double position, int firstSectionIndex, TrackWorld world)
        {
            for (int index = 0; index < node.VectorSections.Length; index++)
            {
                SectionGeometry geometry = world.SectionGeometry[node.VectorSections[index]];

                if (index >= firstSectionIndex && (position <= geometry.Length || index == node.VectorSections.Length - 1))
                    return LocationOnSection(geometry, position);
                position -= geometry.Length;
            }
            return node.Location;
        }

        private static void AppendVector(VectorNode node, double start, double end, int lastSectionIndex, double nodeLength, TrackWorld world,
            List<SectionTraversal> sections, List<NodeTraversal> nodes, int directionSequence, ref double distance)
        {
            if (Math.Abs(end - start) <= DistanceEpsilon)
                return;

            double initialDistance = distance;
            double lower = Math.Min(start, end);
            double upper = Math.Max(start, end);
            int direction = Math.Sign(end - start);
            IEnumerable<int> indexes = Enumerable.Range(0, lastSectionIndex + 1);
            double sectionStart = 0;

            if (direction < 0)
            {
                indexes = indexes.Reverse();
                sectionStart = nodeLength;
            }
            foreach (int index in indexes)
            {
                SectionGeometry geometry = world.SectionGeometry[node.VectorSections[index]];

                if (direction < 0)
                    sectionStart -= geometry.Length;
                double clippedStart = Math.Max(lower, sectionStart);
                double clippedEnd = Math.Min(upper, sectionStart + geometry.Length);
                double offset = sectionStart;

                if (direction > 0)
                    sectionStart += geometry.Length;

                if (clippedEnd - clippedStart <= DistanceEpsilon)
                    continue;

                double from = Math.Clamp((direction > 0 ? clippedStart : clippedEnd) - offset, 0, geometry.Length);
                double to = Math.Clamp((direction > 0 ? clippedEnd : clippedStart) - offset, 0, geometry.Length);
                sections.Add(new SectionTraversal(geometry, from, to, distance));
                distance += clippedEnd - clippedStart;
            }
            if (nodes.Count > 0 && ReferenceEquals(nodes[^1].Node, node) && nodes[^1].DirectionSequence == directionSequence
                && Math.Sign(nodes[^1].End - nodes[^1].Start) == direction && Math.Abs(nodes[^1].End - start) <= DistanceEpsilon)
                nodes[^1] = nodes[^1] with { End = end };
            else
                nodes.Add(new NodeTraversal(node, start, end, initialDistance, directionSequence));
        }

        /// <summary>Whether flattened endpoints require the placed pitch to recover their elevation.</summary>
        public static bool UsesRetainedPitch(VectorSectionNode section)
        {
            ArgumentNullException.ThrowIfNull(section, nameof(section));
            return section.Location.Location.Y == section.EndLocation.Location.Y && section.Direction.X != 0;
        }

        /// <summary>Evaluates the section location, including any retained pitch.</summary>
        public static WorldLocation LocationOnSection(SectionGeometry geometry, double offset)
        {
            ArgumentNullException.ThrowIfNull(geometry, nameof(geometry));

            WorldLocation location = geometry.LocationAt(offset);
            VectorSectionNode section = geometry.Node.VectorSections[geometry.SectionIndex];
            if (!UsesRetainedPitch(section))
                return location;

            // Sections with flattened endpoints may still carry a placed pitch.
            Vector3 delta = WorldLocation.GetDistanceVector(section.Location, location);
            double elevation = section.Location.Location.Y - Math.Tan(section.Direction.X) * (delta.X * Math.Sin(section.Direction.Y) + delta.Z * Math.Cos(section.Direction.Y));
            return new WorldLocation(location.Tile, new Vector3(location.Location.X, (float)elevation, location.Location.Z));
        }
    }
}