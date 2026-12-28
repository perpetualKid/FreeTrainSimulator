using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Track;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Runtime.Track
{
    /// <summary>
    /// Positions itself on a track from a <see cref="WorldLocation"/> and provides virtual movement along the
    /// track geometry, crossing <see cref="VectorSectionNode"/> boundaries within the same <see cref="VectorNode"/>.
    /// Geometry is computed directly from <see cref="VectorSectionNode"/> and <see cref="TrackSection"/> data
    /// using <see cref="WorldLocation"/> math methods.
    /// Each instance is immutable; <see cref="Move"/> and <see cref="InitializeTraveller"/> return new instances
    /// rather than mutating state, enabling snapshot and look-ahead semantics.
    /// </summary>
    public readonly record struct TrackTraveller
    {
        /// <summary>The <see cref="VectorNode"/> (track node) the traveller is currently on, or <see langword="null"/> if not on track.</summary>
        public VectorNode CurrentNode { get; private init; }

        /// <summary>The zero-based index of the current <see cref="VectorSectionNode"/> within <see cref="CurrentNode.VectorSections"/>.</summary>
        public int SectionIndex { get; private init; }

        /// <summary>The individual <see cref="VectorSectionNode"/> within <see cref="CurrentNode"/> that the traveller occupies,
        /// or <see langword="null"/> if not on track.</summary>
        public VectorSectionNode CurrentSection => OnTrack ? CurrentNode.VectorSections[SectionIndex] : null;

        /// <summary>The track-node index of the current <see cref="CurrentNode"/>, or <c>-1</c> if not on track.</summary>
        public int TrackNodeIndex => CurrentNode?.NodeIndex ?? -1;

        /// <summary>The current world location of the traveller on the track.</summary>
        public WorldLocation Location { get; private init; }

        /// <summary><see langword="true"/> when the traveller is positioned on a track section.</summary>
        public bool OnTrack => CurrentNode != null;

        /// <summary>The kind of track database (<see cref="TrackDataBaseType.Rail"/> or <see cref="TrackDataBaseType.Road"/>) this traveller operates on.</summary>
        public TrackDataBaseType TrackDataBaseType { get; private init; }

        /// <summary>Offset in metres from the start of <see cref="CurrentSection"/> to the traveller's position.</summary>
        public double SectionOffset { get; private init; }

        /// <summary>Direction of travel on <see cref="CurrentNode"/>: <see cref="TrackDirection.Ahead"/> advances from
        /// section 0 toward the last section; <see cref="TrackDirection.Reverse"/> retreats toward section 0.
        /// Updated automatically when <see cref="Move"/> crosses a <see cref="VectorNode"/> boundary.</summary>
        public TrackDirection Direction { get; private init; }

        /// <summary>Cached <see cref="SectionGeometry"/> for <see cref="CurrentSection"/>. Set whenever
        /// <see cref="CurrentNode"/> or <see cref="SectionIndex"/> changes; copied automatically by
        /// <see langword="with"/> expressions that only update <see cref="SectionOffset"/> or <see cref="Location"/>.</summary>
        private SectionGeometry CurrentSectionGeometry { get; init; }

        private static SectionGeometry ResolveGeometry(VectorNode node, int sectionIndex)
        {
            if (node == null)
                return null;
            _ = TrackWorld.Instance.SectionGeometry.TryGetValue(node.VectorSections[sectionIndex], out SectionGeometry result);
            return result;
        }

        private static TrackDatabase ResolveDatabase(TrackDataBaseType trackDataBaseType)
            => trackDataBaseType == TrackDataBaseType.Road
                ? TrackWorld.Instance.RoadDatabase
                : TrackWorld.Instance.TrackDatabase;

        /// <summary>
        /// Heading angle (Y-axis rotation in radians) at the traveller's current position in the direction of travel.
        /// For straight sections this equals <see cref="VectorSectionNode.Direction"/>.Y;
        /// for curved sections the angle advances along the arc at rate 1/R per metre of offset.
        /// The value is wrapped to the range (−π, π].
        /// Returns <c>0</c> when the traveller is not on track.
        /// </summary>
        public float Heading
        {
            get
            {
                if (!OnTrack)
                    return 0f;
                float heading = CurrentSection.Direction.Y;
                if (CurrentSectionGeometry?.HasGeometry == true && CurrentSectionGeometry.Curved && CurrentSectionGeometry.Radius > 0)
                    heading += (float)(SectionOffset / CurrentSectionGeometry.Radius) * Math.Sign((float)CurrentSectionGeometry.ArcAngle);
                if (Direction == TrackDirection.Reverse)
                    heading += MathHelper.Pi;
                return MathHelper.WrapAngle(heading);
            }
        }

        /// <summary><see langword="true"/> when the current section is a curved arc.</summary>
        public bool IsCurved => OnTrack && CurrentSectionGeometry?.HasGeometry == true && CurrentSectionGeometry.Curved;

        /// <summary>
        /// Arc radius in metres of the current section.
        /// Returns <c>0</c> for straight sections or when the traveller is not on track.
        /// </summary>
        public double CurveRadius
        {
            get
            {
                return !OnTrack || CurrentSectionGeometry?.HasGeometry != true
                    ? 0.0
                    : CurrentSectionGeometry.Curved ? CurrentSectionGeometry.Radius : 0.0;
            }
        }

        /// <summary>
        /// Total signed arc angle in radians of the current section
        /// (positive = right-hand/clockwise curve; negative = left-hand curve).
        /// Returns <c>0</c> for straight sections or when the traveller is not on track.
        /// </summary>
        public double CurveArcAngle
        {
            get
            {
                return !OnTrack || CurrentSectionGeometry?.HasGeometry != true
                    ? 0.0
                    : CurrentSectionGeometry.Curved ? CurrentSectionGeometry.ArcAngle : 0.0;
            }
        }

        /// <summary>
        /// Total track length of the current <see cref="VectorNode"/> in metres.
        /// Returns <c>0</c> when the traveller is not on track.
        /// </summary>
        public double VectorNodeLength => OnTrack ? TrackWorld.Instance.VectorNodeLength(CurrentNode) : 0.0;

        /// <summary>
        /// Distance in metres from the start of the current <see cref="VectorNode"/> to the traveller's
        /// position, measured in the current <see cref="Direction"/> of travel.
        /// Returns <c>0</c> when the traveller is not on track.
        /// </summary>
        public double VectorNodeOffset
        {
            get
            {
                if (!OnTrack)
                    return 0.0;
                TrackWorld world = TrackWorld.Instance;
                double offset = world.SectionOffset(CurrentNode, SectionIndex) + SectionOffset;
                if (Direction == TrackDirection.Reverse)
                    offset = world.VectorNodeLength(CurrentNode) - offset;
                return offset;
            }
        }

        /// <summary>
        /// Returns a copy of this traveller with the specified <paramref name="direction"/>,
        /// keeping the same node, section, offset, and location.
        /// </summary>
        public TrackTraveller WithDirection(TrackDirection direction) => this with { Direction = direction };

        /// <summary>
        /// Creates a new <see cref="TrackTraveller"/> not yet placed on any track.
        /// </summary>
        /// <param name="trackDataBaseType">Whether the traveller operates on rail (<see cref="TrackDataBaseType.Rail"/>, default)
        /// or road (<see cref="TrackDataBaseType.Road"/>) geometry.</param>
        private TrackTraveller(TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail) : this()
        {
            TrackDataBaseType = trackDataBaseType;
        }

        // Equals and GetHashCode are overridden to include SectionIndex (private, excluded from synthesised record equality)
        // and to use reference equality for CurrentNode (correct for database object identity).
        public readonly bool Equals(TrackTraveller other)
        {
            return TrackDataBaseType == other.TrackDataBaseType
                && ReferenceEquals(CurrentNode, other.CurrentNode)
                && SectionIndex == other.SectionIndex
                && SectionOffset == other.SectionOffset
                && Direction == other.Direction;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(TrackDataBaseType, CurrentNode, SectionIndex, SectionOffset, Direction);
        }

        public override string ToString()
        {
            return $"{{TrackNode Index={TrackNodeIndex} TrackVectorSection Index={SectionIndex} Offset={SectionOffset:F6}}}";
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> placed on the nearest track section within
        /// <see cref="WorldLocation.ProximityTolerance"/> metres of <paramref name="location"/>,
        /// oriented <see cref="TrackDirection.Ahead"/> on the found node.
        /// The returned traveller's <see cref="Location"/> is snapped to the projected point on that section's geometry.
        /// </summary>
        /// <param name="location">The world location to search from.</param>
        /// <param name="trackDataBaseType">Whether to search rail (<see cref="TrackDataBaseType.Rail"/>, default)
        /// or road (<see cref="TrackDataBaseType.Road"/>) geometry.</param>
        /// <returns>A new <see cref="TrackTraveller"/> on the found section, or <see langword="null"/> if none was found.</returns>
        public static TrackTraveller? InitializeTraveller(in WorldLocation location, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
            => InitializeTraveller(location, TrackDirection.Ahead, trackDataBaseType);

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> placed on the nearest track section within
        /// <see cref="WorldLocation.ProximityTolerance"/> metres of <paramref name="location"/>,
        /// oriented in <paramref name="direction"/> on the found node.
        /// The returned traveller's <see cref="Location"/> is snapped to the projected point on that section's geometry.
        /// </summary>
        /// <param name="location">The world location to search from.</param>
        /// <param name="direction">The initial direction of travel on the found <see cref="VectorNode"/>.</param>
        /// <param name="trackDataBaseType">Whether to search rail (<see cref="TrackDataBaseType.Rail"/>, default)
        /// or road (<see cref="TrackDataBaseType.Road"/>) geometry.</param>
        /// <returns>A new <see cref="TrackTraveller"/> on the found section, or <see langword="null"/> if none was found.</returns>
        public static TrackTraveller? InitializeTraveller(in WorldLocation location, TrackDirection direction, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
        {
            SectionGeometry bestGeometry = null;
            WorldLocation bestSnapped = WorldLocation.None;
            double bestOffset = 0.0;
            double bestDistSq = WorldLocation.ProximityTolerance * WorldLocation.ProximityTolerance;

            TrackWorld world = TrackWorld.Instance;
            MapContentType contentType = trackDataBaseType == TrackDataBaseType.Road ? MapContentType.Roads : MapContentType.Tracks;
            ITileIndexedList<ITileCoordinate> bucket = world.ContentByTile[contentType];
            if (bucket == null)
                return null;

            int tileRadius = WorldLocation.IsNearTileBoundary(location) ? 1 : 0;
            foreach (VectorSectionNode section in bucket.BoundingBox(location.Tile, tileRadius).Cast<VectorSectionNode>())
            {
                if (!world.SectionGeometry.TryGetValue(section, out SectionGeometry sectionGeometry) || !sectionGeometry.HasGeometry)
                    continue;

                (WorldLocation snapped, double offset) = SnapToSection(location, section, sectionGeometry, trackDataBaseType);
                double distSq = location.Location.Y == 0
                    ? WorldLocation.GetDistanceSquared2D(location, snapped)
                    : WorldLocation.GetDistanceSquared(location, snapped);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestGeometry = sectionGeometry;
                    bestSnapped = snapped;
                    bestOffset = offset;
                }
            }

            return bestGeometry == null
                ? null
                : new TrackTraveller(trackDataBaseType)
                {
                    CurrentNode = bestGeometry.Node,
                    SectionIndex = bestGeometry.SectionIndex,
                    CurrentSectionGeometry = ResolveGeometry(bestGeometry.Node, bestGeometry.SectionIndex),
                    SectionOffset = bestOffset,
                    Location = ApplyPlacedLocation(bestGeometry, bestOffset, bestSnapped, trackDataBaseType),
                    Direction = direction,
                };
        }

        /// <summary>
        /// Returns all candidate travellers within proximity tolerance of <paramref name="location"/>,
        /// one per unique <see cref="VectorNode"/>, ordered by distance (closest first).
        /// Used when <see cref="InitializeTraveller(in WorldLocation, TrackDirection, TrackDataBaseType)"/>
        /// picks the wrong node near a junction boundary and a fallback search through alternative
        /// nodes is needed.
        /// </summary>
        /// <param name="location">The world location to search from.</param>
        /// <param name="direction">The initial direction of travel on each found node.</param>
        /// <param name="trackDataBaseType">Whether to search rail or road geometry.</param>
        /// <returns>An ordered list of candidates (closest first), possibly empty.</returns>
        private static IReadOnlyList<TrackTraveller> FindAllCandidates(in WorldLocation location, TrackDirection direction, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
        {
            Dictionary<VectorNode, (SectionGeometry geometry, WorldLocation snapped, double offset, double distSq)> bestPerNode = new Dictionary<VectorNode, (SectionGeometry geometry, WorldLocation snapped, double offset, double distSq)>(ReferenceEqualityComparer.Instance);
            double maxDistSq = WorldLocation.ProximityTolerance * WorldLocation.ProximityTolerance;

            TrackWorld world = TrackWorld.Instance;
            MapContentType contentType = trackDataBaseType == TrackDataBaseType.Road ? MapContentType.Roads : MapContentType.Tracks;
            ITileIndexedList<ITileCoordinate> bucket = world.ContentByTile[contentType];
            if (bucket == null)
                return Array.Empty<TrackTraveller>();

            int tileRadius = WorldLocation.IsNearTileBoundary(location) ? 1 : 0;
            foreach (VectorSectionNode section in bucket.BoundingBox(location.Tile, tileRadius).Cast<VectorSectionNode>())
            {
                if (!world.SectionGeometry.TryGetValue(section, out SectionGeometry sectionGeometry) || !sectionGeometry.HasGeometry)
                    continue;

                (WorldLocation snapped, double offset) = SnapToSection(location, section, sectionGeometry, trackDataBaseType);
                double distSq = location.Location.Y == 0
                    ? WorldLocation.GetDistanceSquared2D(location, snapped)
                    : WorldLocation.GetDistanceSquared(location, snapped);
                if (distSq < maxDistSq)
                {
                    VectorNode parentNode = sectionGeometry.Node;
                    if (!bestPerNode.TryGetValue(parentNode, out var existing) || distSq < existing.distSq)
                        bestPerNode[parentNode] = (sectionGeometry, snapped, offset, distSq);
                }
            }

            return bestPerNode.OrderBy(kv => kv.Value.distSq)
                .Select(kv => new TrackTraveller(trackDataBaseType)
                {
                    CurrentNode = kv.Value.geometry.Node,
                    SectionIndex = kv.Value.geometry.SectionIndex,
                    CurrentSectionGeometry = ResolveGeometry(kv.Value.geometry.Node, kv.Value.geometry.SectionIndex),
                    SectionOffset = kv.Value.offset,
                    Location = ApplyPlacedLocation(kv.Value.geometry, kv.Value.offset, kv.Value.snapped, trackDataBaseType),
                    Direction = direction,
                })
                .ToList();
        }

        /// <summary>
        /// Creates a new <see cref="TrackTraveller"/> at <paramref name="startLocation"/> oriented toward
        /// <paramref name="nextLocation"/>.  All nearby <see cref="VectorNode"/> candidates are tried;
        /// for each, both travel directions are evaluated using a walk-based projection (see
        /// <see cref="WalkDistanceToLocation"/>) which is robust for imprecise path node locations.
        /// </summary>
        /// <param name="startLocation">The world location where the traveller is placed.</param>
        /// <param name="nextLocation">A second path node location used to determine the direction of travel.</param>
        /// <param name="trackDataBaseType">Whether to search rail or road geometry.</param>
        /// <returns>A directed <see cref="TrackTraveller"/>.</returns>
        /// <exception cref="InvalidDataException">Thrown when <paramref name="startLocation"/> cannot be found in the track database.</exception>
        public static TrackTraveller InitializeDirectedTraveller(in WorldLocation startLocation, in WorldLocation nextLocation, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
        {
            IReadOnlyList<TrackTraveller> candidates = FindAllCandidates(startLocation, TrackDirection.Ahead, trackDataBaseType);
            if (candidates.Count == 0)
                throw new InvalidDataException($"{startLocation} could not be found in the track database.");

            foreach (TrackTraveller candidate in candidates)
            {
                float? fwDist = candidate.WalkDistanceToLocation(nextLocation, forward: true, float.MaxValue);
                float? bwDist = candidate.WalkDistanceToLocation(nextLocation, forward: false, float.MaxValue);

                // Prefer forward when both directions reach the target and forward is shorter (or equal).
                if (fwDist.HasValue && (!bwDist.HasValue || fwDist.Value <= bwDist.Value))
                    return candidate;
                if (bwDist.HasValue)
                    return candidate.Reverse();
            }

            // No candidate can reach nextLocation — fall back to the closest candidate facing forward.
            return candidates[0];
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> placed near <paramref name="location"/>, preferring a specific
        /// vector node identified by <paramref name="trackNodeIndex"/> when available.
        /// Returns <see langword="null"/> when the node index is invalid, not a vector node,
        /// or the location cannot be snapped onto the preferred node within tolerance.
        /// </summary>
        /// <param name="location">The world location to search from.</param>
        /// <param name="trackNodeIndex">Preferred track-node index to disambiguate snapping near junction boundaries.</param>
        /// <param name="direction">The initial direction of travel on the found node.</param>
        /// <param name="trackDataBaseType">Whether to search rail (<see cref="TrackDataBaseType.Rail"/>, default)
        /// or road (<see cref="TrackDataBaseType.Road"/>) geometry.</param>
        /// <returns>A new <see cref="TrackTraveller"/> on the preferred node, or <see langword="null"/> if not possible.</returns>
        public static TrackTraveller? InitializeTraveller(in WorldLocation location, int trackNodeIndex, TrackDirection direction, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
        {
            TrackDatabase trackDatabase = ResolveDatabase(trackDataBaseType);

            return trackDatabase != null
                && trackDatabase.TrackNodes[trackNodeIndex] is VectorNode node
                ? InitializeTraveller(location, node, direction, trackDataBaseType)
                : null;
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> placed on the nearest track section within
        /// <see cref="WorldLocation.ProximityTolerance"/> metres of <paramref name="location"/>
        /// restricted to the specified <paramref name="node"/>, oriented in <paramref name="direction"/>.
        /// The returned traveller's <see cref="Location"/> is snapped to the projected point on that section's geometry.
        /// </summary>
        /// <param name="location">The world location to search from.</param>
        /// <param name="node">The <see cref="VectorNode"/> to restrict the section search to.</param>
        /// <param name="direction">The initial direction of travel on <paramref name="node"/>.</param>
        /// <param name="trackDataBaseType">Whether to search rail (<see cref="TrackDataBaseType.Rail"/>, default)
        /// or road (<see cref="TrackDataBaseType.Road"/>) geometry.</param>
        /// <returns>A new <see cref="TrackTraveller"/> on the found section, or <see langword="null"/> if none was found.</returns>
        public static TrackTraveller? InitializeTraveller(in WorldLocation location, VectorNode node, TrackDirection direction = TrackDirection.Ahead, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
            => InitializeTraveller(location, node, direction, trackDataBaseType, WorldLocation.ProximityTolerance);

        /// <summary>
        /// Snaps to the specified node using a caller-supplied proximity limit in metres.
        /// Returns null when no section is strictly within that limit; no endpoint fallback is applied.
        /// </summary>
        public static TrackTraveller? InitializeTraveller(in WorldLocation location, VectorNode node, TrackDirection direction, TrackDataBaseType trackDataBaseType, double proximityTolerance)
            => SnapOnNode(location, node, direction, trackDataBaseType, proximityTolerance, true, out _);

        /// <summary>Resolves an authored anchor against stored plan geometry, then places the traveller on the rail.</summary>
        public static TrackTraveller? InitializeFromPathAnchor(in WorldLocation location, VectorNode node, TrackDirection direction, out double projectionErrorSquared)
            => SnapOnNode(location, node, direction, TrackDataBaseType.Rail, WorldLocation.ProximityTolerance, false, out projectionErrorSquared);

        private static TrackTraveller? SnapOnNode(in WorldLocation location, VectorNode node, TrackDirection direction, TrackDataBaseType trackDataBaseType,
            double proximityTolerance, bool usePhysicalProjection, out double projectionErrorSquared)
        {
            ArgumentNullException.ThrowIfNull(node);
            if (!double.IsFinite(proximityTolerance) || proximityTolerance <= 0)
                throw new ArgumentOutOfRangeException(nameof(proximityTolerance));

            int bestIndex = -1;
            WorldLocation bestSnapped = WorldLocation.None;
            double bestOffset = 0.0;
            double bestDistSq = proximityTolerance * proximityTolerance;

            foreach ((VectorSectionNode section, int idx) in node.VectorSections.IndexedSelect())
            {
                if (!TrackWorld.Instance.SectionGeometry.TryGetValue(section, out SectionGeometry sectionGeometry) || !sectionGeometry.HasGeometry)
                    continue;

                (WorldLocation snapped, double offset) = usePhysicalProjection
                    ? SnapToSection(location, section, sectionGeometry, trackDataBaseType)
                    : SnapToPlanSection(location, section, sectionGeometry);
                double distSq = location.Location.Y == 0
                    ? WorldLocation.GetDistanceSquared2D(location, snapped)
                    : WorldLocation.GetDistanceSquared(location, snapped);
                if (distSq < bestDistSq)
                {
                    bestDistSq = distSq;
                    bestIndex = idx;
                    bestSnapped = snapped;
                    bestOffset = offset;
                }
            }

            projectionErrorSquared = bestIndex < 0 ? double.PositiveInfinity : bestDistSq;
            if (bestIndex < 0)
                return null;

            SectionGeometry geometry = ResolveGeometry(node, bestIndex);
            return new TrackTraveller(trackDataBaseType)
            {
                CurrentNode = node,
                SectionIndex = bestIndex,
                CurrentSectionGeometry = geometry,
                SectionOffset = bestOffset,
                Location = usePhysicalProjection && location.Location.Y != 0
                    ? bestSnapped : ApplyPlacedLocation(geometry, bestOffset, bestSnapped, trackDataBaseType),
                Direction = direction,
            };
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> placed directly at the specified
        /// <paramref name="node"/>, <paramref name="sectionIndex"/>, and <paramref name="sectionOffset"/>
        /// without any geometry snapping.
        /// Intended for deserialization and turntable/transfer-table repositioning where the exact
        /// node, section, and offset are already known.
        /// </summary>
        /// <param name="node">The <see cref="VectorNode"/> to place the traveller on.</param>
        /// <param name="sectionIndex">Zero-based index of the section within <paramref name="node"/>.</param>
        /// <param name="sectionOffset">Offset in metres from the start of the section.</param>
        /// <param name="direction">Direction of travel on <paramref name="node"/>.</param>
        /// <param name="trackDataBaseType">Rail or road database.</param>
        /// <returns>A new <see cref="TrackTraveller"/> at the specified position.</returns>
        public static TrackTraveller InitializeTraveller(VectorNode node, int sectionIndex, double sectionOffset,
            TrackDirection direction = TrackDirection.Ahead, TrackDataBaseType trackDataBaseType = TrackDataBaseType.Rail)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new TrackTraveller(trackDataBaseType)
            {
                CurrentNode = node,
                SectionIndex = sectionIndex,
                CurrentSectionGeometry = ResolveGeometry(node, sectionIndex),
                SectionOffset = sectionOffset,
                Location = ComputeTravellerLocation(TrackWorld.Instance, node, sectionIndex, sectionOffset, trackDataBaseType),
                Direction = direction,
            };
        }

        /// <summary>
        /// Creates a <see cref="TrackTravellerSaveState"/> capturing the traveller's current position.
        /// Use the static <see cref="InitializeTraveller(TrackTravellerSaveState)"/> overload to restore.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown when the traveller is not on track.</exception>
        public ValueTask<TrackTravellerSaveState> Snapshot()
        {
            return !OnTrack
                ? throw new InvalidOperationException("Cannot snapshot a traveller that is not on track.")
                : ValueTask.FromResult(new TrackTravellerSaveState
            {
                TrackNodeIndex = TrackNodeIndex,
                SectionIndex = SectionIndex,
                SectionOffset = SectionOffset,
                Direction = Direction,
                TrackDataBaseType = TrackDataBaseType,
            });
        }

        /// <summary>
        /// Restores a <see cref="TrackTraveller"/> from a previously taken <see cref="TrackTravellerSaveState"/>,
        /// re-placing it at the exact node, section, and offset recorded at snapshot time.
        /// </summary>
        /// <param name="saveState">The save state produced by <see cref="Snapshot"/>.</param>
        /// <returns>
        /// A new <see cref="TrackTraveller"/> at the saved position, or <see langword="null"/> when
        /// the referenced node index is out of range or is not a <see cref="VectorNode"/>.
        /// </returns>
        public static TrackTraveller? InitializeTraveller(TrackTravellerSaveState saveState)
        {
            ArgumentNullException.ThrowIfNull(saveState);
            TrackDatabase trackDatabase = ResolveDatabase(saveState.TrackDataBaseType);
            if (trackDatabase == null)
                return null;
            if (saveState.TrackNodeIndex >= trackDatabase.TrackNodes.Length)
                return null;
            if (trackDatabase.TrackNodes[saveState.TrackNodeIndex] is not VectorNode node)
                return null;
            if (saveState.SectionIndex >= node.VectorSections.Length)
                return null;
            return InitializeTraveller(node, saveState.SectionIndex, saveState.SectionOffset, saveState.Direction, saveState.TrackDataBaseType);
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> moved <paramref name="distance"/> metres along the track,
        /// crossing <see cref="VectorSectionNode"/> and <see cref="VectorNode"/> boundaries as needed.
        /// This instance is not modified.
        /// The direction of travel is taken from this traveller's <see cref="Direction"/> property;
        /// a negative <paramref name="distance"/> reverses the effective direction.
        /// At a <see cref="JunctionNode"/> boundary, the active path from <see cref="TrackWorld.SwitchStates"/> is followed.
        /// At an <see cref="EndNode"/> boundary, movement halts at the end-of-track position.
        /// </summary>
        /// <param name="distance">Distance in metres. A negative value reverses the effective direction of travel.</param>
        /// <returns>A new <see cref="TrackTraveller"/> at the resulting position.</returns>
        public TrackTraveller Move(float distance) => MoveCore(distance, false, out _);

        /// <summary>Moves along track and reports the nonnegative distance left untraveled at a blocked boundary.</summary>
        public TrackTraveller Move(double distance, out double untraveledDistance) => Move(distance, false, out untraveledDistance);

        /// <summary>Moves using either the active switch selections or the native default routes.</summary>
        public TrackTraveller Move(double distance, bool useDefaultSwitchRoutes, out double untraveledDistance)
        {
            if (!double.IsFinite(distance))
                throw new ArgumentOutOfRangeException(nameof(distance));

            return MoveCore(distance, useDefaultSwitchRoutes, out untraveledDistance);
        }

        private TrackTraveller MoveCore(double distance, bool useDefaultSwitchRoutes, out double untraveledDistance)
        {
            if (!OnTrack)
                throw new InvalidOperationException("Traveller is not on a track. Call InitializeTraveller first.");

            bool forward = Direction == TrackDirection.Ahead;
            bool negativeDistance = distance < 0;
            if (negativeDistance)
            {
                forward = !forward;
                distance = -distance;
            }

            TrackTraveller result = MoveInternal(distance, forward, useDefaultSwitchRoutes, out untraveledDistance);

            // Legacy Traveller.Move does ReverseDirection → walk → ReverseDirection when distance
            // is negative, preserving the original direction. MoveInternal sets the final direction
            // from the walking state, so apply the matching reversal here.
            if (negativeDistance)
                result = result with { Direction = result.Direction.Reverse() };

            return result;
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> with the direction of travel reversed,
        /// at the same position. Immutable equivalent of the legacy <c>Traveller.ReverseDirection()</c>.
        /// </summary>
        public TrackTraveller Reverse()
            => this with { Direction = Direction.Reverse() };

        /// <summary>
        /// Calculates the distance in metres along the track from this traveller's current position
        /// to <paramref name="other"/>'s position, travelling in the current <see cref="Direction"/>.
        /// Uses the exact node, section index, and offset of <paramref name="other"/> — no geometry snapping.
        /// Junction switch states from <see cref="TrackWorld.SwitchStates"/> are respected.
        /// </summary>
        /// <param name="other">The target traveller to measure to.</param>
        /// <param name="maxDistance">Maximum track distance to search. Defaults to <see cref="float.MaxValue"/>.</param>
        /// <returns>
        /// The track distance in metres if <paramref name="other"/> is reachable within <paramref name="maxDistance"/>
        /// in the current direction; otherwise <see langword="null"/>.
        /// </returns>
        public float? DistanceTo(in TrackTraveller other, float maxDistance = float.MaxValue)
        {
            return !OnTrack || !other.OnTrack || other.TrackDataBaseType != TrackDataBaseType
                ? null
                : DistanceToTravellerInternal(other, Direction == TrackDirection.Ahead, maxDistance);
        }

        /// <summary>
        /// Calculates the distance in metres along the track from this traveller's current position
        /// to the nearest snapped point to <paramref name="location"/>, travelling in the current <see cref="Direction"/>.
        /// Returns <see langword="null"/> if the location cannot be snapped to track or is not reachable in the current direction.
        /// </summary>
        /// <param name="location">The world location to measure to.</param>
        /// <param name="maxDistance">Maximum track distance to search. Defaults to <see cref="float.MaxValue"/>.</param>
        public float? DistanceTo(in WorldLocation location, float maxDistance = float.MaxValue)
        {
            TrackTraveller? target = InitializeTraveller(location, TrackDataBaseType);
            return target.HasValue ? DistanceTo(target.Value, maxDistance) : null;
        }

        /// <summary>
        /// Calculates the distance in metres along the track from this traveller's current position
        /// to the nearest snapped point to <paramref name="location"/> on <paramref name="restrictToNode"/>,
        /// travelling in the current <see cref="Direction"/>.
        /// Returns <see langword="null"/> if the location cannot be snapped onto the node or is not reachable in the current direction.
        /// </summary>
        /// <param name="location">The world location to measure to.</param>
        /// <param name="restrictToNode">The <see cref="VectorNode"/> to restrict the snap to.</param>
        /// <param name="maxDistance">Maximum track distance to search. Defaults to <see cref="float.MaxValue"/>.</param>
        public float? DistanceTo(in WorldLocation location, VectorNode restrictToNode, float maxDistance = float.MaxValue)
        {
            TrackTraveller? target = restrictToNode != null
                ? InitializeTraveller(location, restrictToNode)
                : InitializeTraveller(location, TrackDataBaseType);
            return target.HasValue ? DistanceTo(target.Value, maxDistance) : null;
        }

        /// <summary>
        /// Returns a new <see cref="TrackTraveller"/> positioned at the start of the next
        /// <see cref="VectorSectionNode"/> in the current direction of travel.
        /// Advances within the same <see cref="VectorNode"/> when possible; otherwise crosses the
        /// node boundary through any intervening <see cref="JunctionNode"/>, following the active
        /// switch state from <see cref="TrackWorld.SwitchStates"/>.
        /// This instance is not modified.
        /// </summary>
        /// <returns>
        /// A new <see cref="TrackTraveller"/> at the start of the next section, or
        /// <see langword="null"/> when an <see cref="EndNode"/> is reached or the topology is inconsistent.
        /// </returns>
        public TrackTraveller? AdvanceToNextSection()
            => AdvanceToNextSection(false);

        /// <summary>Advances using either the active switch selections or the native default routes.</summary>
        public TrackTraveller? AdvanceToNextSection(bool useDefaultSwitchRoutes)
        {
            if (!OnTrack)
                return null;

            bool forward = Direction == TrackDirection.Ahead;

            if (forward && SectionIndex < CurrentNode.VectorSections.Length - 1)
            {
                int next = SectionIndex + 1;
                return this with
                {
                    SectionIndex = next,
                    CurrentSectionGeometry = ResolveGeometry(CurrentNode, next),
                    SectionOffset = 0,
                    Location = ComputeTravellerLocation(TrackWorld.Instance, CurrentNode, next, 0, TrackDataBaseType)
                };
            }

            if (!forward && SectionIndex > 0)
            {
                int next = SectionIndex - 1;
                double offset = TrackWorld.Instance.SectionLength(CurrentNode, next);
                return this with
                {
                    SectionIndex = next,
                    CurrentSectionGeometry = ResolveGeometry(CurrentNode, next),
                    SectionOffset = offset,
                    Location = ComputeTravellerLocation(TrackWorld.Instance, CurrentNode, next, offset, TrackDataBaseType)
                };
            }

            // At a node boundary — attempt to cross it.
            TrackWorld world = TrackWorld.Instance;
            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            VectorNode node = CurrentNode;
            int index = SectionIndex;
            double sectionOffset = 0.0;

            bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref sectionOffset, forward, useDefaultSwitchRoutes);
            if (!newForward.HasValue)
                return null;

            TrackDirection newDirection = newForward.Value ? TrackDirection.Ahead : TrackDirection.Reverse;
            WorldLocation newLocation = ComputeTravellerLocation(world, node, index, sectionOffset, TrackDataBaseType);
            return this with { CurrentNode = node, SectionIndex = index, CurrentSectionGeometry = ResolveGeometry(node, index), SectionOffset = sectionOffset, Location = newLocation, Direction = newDirection };
        }

        /// <summary>
        /// Walks in the current direction of travel until the first <see cref="JunctionNode"/> boundary is reached,
        /// returning the junction and the <see cref="VectorNode"/> that immediately precedes it.
        /// Sections within the same <see cref="VectorNode"/> are traversed freely;
        /// this method stops at the junction rather than crossing it.
        /// </summary>
        /// <returns>
        /// A tuple of the found <see cref="JunctionNode"/> and its immediately preceding <see cref="VectorNode"/>,
        /// or <see langword="null"/> when an <see cref="EndNode"/> is reached before any junction.
        /// </returns>
        public (JunctionNode Junction, VectorNode ApproachNode)? NextJunction()
        {
            if (!OnTrack)
                return null;

            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            if (trackDatabase == null)
                return null;

            TrackTraveller current = this;

            while (true)
            {
                bool forward = current.Direction == TrackDirection.Ahead;
                bool atNodeBoundary = forward
                    ? current.SectionIndex == current.CurrentNode.VectorSections.Length - 1
                    : current.SectionIndex == 0;

                if (atNodeBoundary)
                {
                    TrackNodeBase neighbor = trackDatabase.TrackNodes[
                        trackDatabase.TrackNodeConnectors[current.CurrentNode.NodeIndex].TrackNodeConnectors[forward ? 1 : 0].Link];
                    if (neighbor is JunctionNode junctionNode)
                        return (junctionNode, current.CurrentNode);
                    if (neighbor is EndNode)
                        return null;
                }

                TrackTraveller? next = current.AdvanceToNextSection();
                if (!next.HasValue)
                    return null;

                current = next.Value;
            }
        }

        /// <summary>
        /// Tests whether the traveller is about to cross a <see cref="VectorNode"/> boundary in its direction of travel
        /// into a <see cref="JunctionNode"/> that is a trailing switch whose active route is not the current approach branch.
        /// A trailing switch is one where this traveller arrives from a branch connector (out-pin), not the stem (in-pin).
        /// If the branch index does not match <see cref="TrackWorld.SwitchStates"/> for that junction, the switch is set against.
        /// </summary>
        /// <param name="misalignedJunction">
        /// When the method returns <see langword="true"/>, the <see cref="JunctionNode"/> whose switch state
        /// does not align with the current approach branch; otherwise <see langword="null"/>.
        /// </param>
        /// <returns>
        /// <see langword="true"/> when the traveller is at the last section boundary in its direction of travel,
        /// the boundary connects to a <see cref="JunctionNode"/>, and the approach branch index does not match
        /// the active switch route; otherwise <see langword="false"/>.
        /// </returns>
        public bool IsTrailingMisalignedSwitch(out JunctionNode misalignedJunction)
        {
            misalignedJunction = null;
            if (!OnTrack)
                return false;

            bool forward = Direction == TrackDirection.Ahead;
            bool atNodeBoundary = forward
                ? SectionIndex == CurrentNode.VectorSections.Length - 1
                : SectionIndex == 0;

            if (!atNodeBoundary)
                return false;

            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            if (trackDatabase == null)
                return false;

            // Connector[0] = start end, Connector[1] = finish end of a VectorNode.
            ImmutableArray<TrackNodeConnector> ownConnectors = trackDatabase.TrackNodeConnectors[CurrentNode.NodeIndex].TrackNodeConnectors;
            TrackNodeConnector exitConnector = forward ? ownConnectors[1] : ownConnectors[0];

            if (trackDatabase.TrackNodes[exitConnector.Link] is not JunctionNode junctionNode)
                return false;

            TrackNodeConnectorIndex jConns = trackDatabase.TrackNodeConnectors[junctionNode.NodeIndex];
            int incomingIdx = -1;
            for (int i = 0; i < jConns.TrackNodeConnectors.Length; i++)
            {
                if (jConns.TrackNodeConnectors[i].Link == CurrentNode.NodeIndex)
                {
                    incomingIdx = i;
                    break;
                }
            }

            // Stem approach (facing switch): the switch state selects the outgoing branch — no misalignment possible.
            if (incomingIdx < 0 || incomingIdx < jConns.InboundCount)
                return false;

            // Trailing switch: check whether this branch is the active switch route.
            int branchIndex = incomingIdx - jConns.InboundCount;
            int switchState = TrackWorld.Instance.SwitchStates.TryGetValue(junctionNode.NodeIndex, out int state) ? state : 0;
            if (branchIndex == switchState)
                return false;

            misalignedJunction = junctionNode;
            return true;
        }

        /// <summary>
        /// Tests whether the node boundary in the current direction of travel is an <see cref="EndNode"/>,
        /// indicating end-of-track. Does not move the traveller.
        /// </summary>
        /// <returns><see langword="true"/> when the adjacent node boundary in the current direction is an <see cref="EndNode"/>; otherwise <see langword="false"/>.</returns>
        public bool IsNextNodeEndOfTrack()
        {
            if (!OnTrack)
                return false;

            bool forward = Direction == TrackDirection.Ahead;

            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            if (trackDatabase == null)
                return false;

            // VectorNode connectors: [0] = start end, [1] = finish end.
            ImmutableArray<TrackNodeConnector> ownConnectors = trackDatabase.TrackNodeConnectors[CurrentNode.NodeIndex].TrackNodeConnectors;
            TrackNodeConnector exitConnector = forward ? ownConnectors[1] : ownConnectors[0];
            return trackDatabase.TrackNodes[exitConnector.Link] is EndNode;
        }

        /// <summary>
        /// Checks whether the traveller is pinned at a <see cref="VectorNode"/> boundary that
        /// connects to an <see cref="EndNode"/>. <see cref="IsNextNodeEndOfTrack"/> returns
        /// <see langword="true"/> for the entire <see cref="VectorNode"/>; this method adds a
        /// proximity check so that end-of-track recovery only fires when the traveller is
        /// actually at (or very near) the boundary.
        /// </summary>
        public bool IsNearEndOfTrack()
        {
            if (!IsNextNodeEndOfTrack())
                return false;

            // VectorNodeOffset is direction-aware, so VectorNodeLength - VectorNodeOffset
            // always gives the distance to the exit boundary in the direction of travel.
            double distanceToBoundary = VectorNodeLength - VectorNodeOffset;

            return distanceToBoundary < 0.1;
        }

        /// <summary>
        /// Returns the signed curvature (1/R) at the traveller's current position.
        /// Positive values curve right (positive arc angle), negative values curve left.
        /// Returns <c>0</c> for straight sections or when the traveller is not on track.
        /// </summary>
        public float GetCurvature()
        {
            return !OnTrack || CurrentSectionGeometry?.HasGeometry != true || !CurrentSectionGeometry.Curved
                ? 0f
                : (float)(Math.Sign(CurrentSectionGeometry.ArcAngle) / CurrentSectionGeometry.Radius);
        }

        /// <summary>
        /// Returns the super-elevation rotation in radians at the traveller's current position.
        /// Positive values tilt the track to the right relative to the direction of travel.
        /// Returns <c>0</c> when no elevation data is set, the section is straight, or the traveller is not on track.
        /// Elevation data is populated by <c>Orts.Simulation.SuperElevation</c> at simulation start.
        /// </summary>
        public float GetSuperElevation()
        {
            if (!OnTrack || CurrentSectionGeometry?.HasGeometry != true || !CurrentSectionGeometry.Curved)
                return 0f;
            if (MathF.Abs(CurrentSectionGeometry.MaxElevation) < 0.001f)
                return 0f;

            int sign = (Math.Sign((float)CurrentSectionGeometry.ArcAngle) > 0) ^ (Direction == TrackDirection.Reverse) ? -1 : 1;
            float elevation = CurrentSectionGeometry.MaxElevation * sign;

            if (SectionOffset < CurrentSectionGeometry.Length / 2)
            {
                // Start of the curve; ramp up unless StartElevation is already at full tilt.
                return MathF.Abs(CurrentSectionGeometry.StartElevation) < 0.001f
                    ? elevation * (float)(SectionOffset * 2 / CurrentSectionGeometry.Length)
                    : elevation;
            }

            // End of the curve; ramp down unless EndElevation is already at full tilt.
            return MathF.Abs(CurrentSectionGeometry.EndElevation) < 0.001f
                ? elevation * (float)((CurrentSectionGeometry.Length - SectionOffset) * 2 / CurrentSectionGeometry.Length)
                : elevation;
        }

        /// <summary>
        /// Returns the average super-elevation over this position and a position
        /// <paramref name="smoothingOffset"/> metres ahead, providing a smoothed value
        /// for rendering purposes.
        /// </summary>
        public float GetSuperElevation(float smoothingOffset)
        {
            return (GetSuperElevation() + Move(smoothingOffset).GetSuperElevation()) / 2;
        }

        /// <summary>
        /// Returns the desired body-tilt Z-rotation in radians for a vehicle travelling at
        /// <paramref name="speedMpS"/> metres per second, based on curve direction.
        /// Returns <c>0</c> when speed is below 12 m/s (~43 km/h), the section is straight,
        /// or the traveller is not on track.
        /// </summary>
        public float FindTiltedZ(float speedMpS)
        {
            if (speedMpS < 12 || !OnTrack)
                return 0f;
            if (CurrentSectionGeometry?.HasGeometry != true || !CurrentSectionGeometry.Curved)
                return 0f;
            float maxv = 0.14f * speedMpS / 40f;
            int sign = -Math.Sign((float)CurrentSectionGeometry.ArcAngle);
            float desiredZ = (Direction == TrackDirection.Ahead ? 1 : -1) * sign > 0 ? 1f : -1f;
            return desiredZ * maxv;
        }

        // Moves remaining metres using mutable locals; forward=true advances through VectorSections, false retreats.
        // Halts silently at an EndNode; the caller receives the pinned boundary position.
        private TrackTraveller MoveInternal(double remaining, bool forward, bool useDefaultSwitchRoutes, out double untraveledDistance)
        {
            // Resolve once — TryCrossNodeBoundary is called on every node boundary crossing.
            TrackWorld world = TrackWorld.Instance;
            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            VectorNode node = CurrentNode;
            int index = SectionIndex;
            double offset = SectionOffset;

            int crossingsWithoutProgress = 0;
            while (remaining > 0.0)
            {
                double previousRemaining = remaining;
                if (forward)
                {
                    double sectionLength = world.SectionLength(node, index);
                    double available = sectionLength - offset;

                    if (remaining <= available)
                    {
                        offset += remaining;
                        remaining = 0.0;
                    }
                    else
                    {
                        remaining -= available;
                        if (index < node.VectorSections.Length - 1)
                        {
                            index++;
                            offset = 0.0;
                        }
                        else
                        {
                            offset = sectionLength;
                            bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref offset, true, useDefaultSwitchRoutes);
                            if (!newForward.HasValue)
                                break;
                            forward = newForward.Value;
                        }
                    }
                }
                else
                {
                    double available = offset;

                    if (remaining <= available)
                    {
                        offset -= remaining;
                        remaining = 0.0;
                    }
                    else
                    {
                        remaining -= available;
                        if (index > 0)
                        {
                            index--;
                            offset = world.SectionLength(node, index);
                        }
                        else
                        {
                            offset = 0.0;
                            bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref offset, false, useDefaultSwitchRoutes);
                            if (!newForward.HasValue)
                                break;
                            forward = newForward.Value;
                        }
                    }
                }
                if (remaining < previousRemaining)
                    crossingsWithoutProgress = 0;
                else if (++crossingsWithoutProgress > world.SectionGeometry.Count * 2L)
                    throw new InvalidOperationException("Track traversal cannot consume the requested distance.");
            }

            untraveledDistance = remaining;
            WorldLocation newLocation = ComputeTravellerLocation(world, node, index, offset, TrackDataBaseType);
            TrackDirection newDirection = forward ? TrackDirection.Ahead : TrackDirection.Reverse;
            return this with { CurrentNode = node, SectionIndex = index, CurrentSectionGeometry = ResolveGeometry(node, index), SectionOffset = offset, Location = newLocation, Direction = newDirection };
        }

        /// <summary>
        /// Walks sections from the current position, projecting <paramref name="location"/> onto each
        /// walked section via <see cref="SnapToSection"/>. Returns the track distance to the first
        /// section whose projection falls within the section interior (not clamped to a boundary).
        /// Unlike <see cref="DistanceTo(in WorldLocation, float)"/>, this method does not pre-snap
        /// the target via <see cref="InitializeTraveller(in WorldLocation, TrackDataBaseType)"/>,
        /// making it robust for imprecise locations (e.g., .pat path nodes that may be several
        /// metres off track).
        /// </summary>
        private float? WalkDistanceToLocation(in WorldLocation location, bool forward, float maxDistance)
        {
            TrackWorld world = TrackWorld.Instance;
            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            VectorNode node = CurrentNode;
            int index = SectionIndex;
            double entryOffset = SectionOffset;
            double accumulated = 0.0;

            while (accumulated < maxDistance)
            {
                double sectionLength = world.SectionLength(node, index);
                VectorSectionNode section = node.VectorSections[index];

                if (world.SectionGeometry.TryGetValue(section, out SectionGeometry geom) && geom.HasGeometry && sectionLength > 0)
                {
                    double offset = TrackDataBaseType == TrackDataBaseType.Rail && geom.HasTiltedPlacement && location.Location.Y != 0
                        ? geom.ProjectOntoPlacedSection(section.Location, location)
                        : SnapToPlanSection(location, section, geom).offset;

                    // SnapToSection clamps the offset to [0, sectionLength]. An offset at a
                    // boundary means the target projects outside this section, so we only
                    // accept genuinely interior projections.
                    const double epsilon = 1e-4;
                    if (offset > epsilon && offset < sectionLength - epsilon)
                    {
                        bool targetAhead = forward ? offset >= entryOffset : offset <= entryOffset;
                        if (targetAhead)
                            return (float)(accumulated + Math.Abs(offset - entryOffset));
                        // Target projects onto this section but behind our entry point.
                        return null;
                    }
                }

                // No match on this section — accumulate remaining distance and advance.
                if (sectionLength > 0.0)
                    accumulated += forward ? sectionLength - entryOffset : entryOffset;

                if (forward)
                {
                    if (index < node.VectorSections.Length - 1)
                    {
                        index++;
                        entryOffset = 0.0;
                    }
                    else
                    {
                        bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref entryOffset, atEnd: true);
                        if (!newForward.HasValue)
                            return null;
                        forward = newForward.Value;
                    }
                }
                else
                {
                    if (index > 0)
                    {
                        index--;
                        entryOffset = world.SectionLength(node, index);
                    }
                    else
                    {
                        bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref entryOffset, atEnd: false);
                        if (!newForward.HasValue)
                            return null;
                        forward = newForward.Value;
                    }
                }
            }

            return null;
        }

        // Walks sections in the given direction, matching the target traveller by node reference and section index.
        // Avoids geometry snapping; uses the other traveller's exact SectionOffset for the distance computation.
        private float? DistanceToTravellerInternal(in TrackTraveller other, bool forward, float maxDistance)
        {
            // Resolve once — TryCrossNodeBoundary is called on every node boundary crossing.
            TrackWorld world = TrackWorld.Instance;
            TrackDatabase trackDatabase = ResolveDatabase(TrackDataBaseType);

            VectorNode node = CurrentNode;
            int index = SectionIndex;
            double entryOffset = SectionOffset;
            double accumulated = 0.0;

            while (accumulated < maxDistance)
            {
                if (ReferenceEquals(node, other.CurrentNode) && index == other.SectionIndex)
                {
                    // Verify the target's offset is ahead of our entry point in the current direction.
                    bool ahead = forward ? other.SectionOffset >= entryOffset : other.SectionOffset <= entryOffset;
                    if (!ahead)
                        return null;
                    float distance = (float)(accumulated + Math.Abs(other.SectionOffset - entryOffset));
                    return distance <= maxDistance ? distance : null;
                }

                // Accumulate the remaining distance in the current section and advance.
                double sectionLength = world.SectionLength(node, index);
                if (sectionLength > 0.0)
                    accumulated += forward ? sectionLength - entryOffset : entryOffset;

                if (forward)
                {
                    if (index < node.VectorSections.Length - 1)
                    {
                        index++;
                        entryOffset = 0.0;
                    }
                    else
                    {
                        bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref entryOffset, atEnd: true);
                        if (!newForward.HasValue)
                            return null;
                        forward = newForward.Value;
                    }
                }
                else
                {
                    if (index > 0)
                    {
                        index--;
                        entryOffset = world.SectionLength(node, index);
                    }
                    else
                    {
                        bool? newForward = TryCrossNodeBoundary(trackDatabase, ref node, ref index, ref entryOffset, atEnd: false);
                        if (!newForward.HasValue)
                            return null;
                        forward = newForward.Value;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Attempts to cross the VectorNode boundary the traveller has just reached, updating
        /// <paramref name="node"/>, <paramref name="sectionIndex"/>, and <paramref name="sectionOffset"/> in place.
        /// <paramref name="atEnd"/> = <see langword="true"/> means the end-of-node (section array tail) boundary was hit;
        /// <see langword="false"/> means the start-of-node (section array head) boundary was hit.
        /// </summary>
        /// <returns>
        /// <see langword="true"/> to continue moving forward through sections on the new node,
        /// <see langword="false"/> to continue in reverse, or <see langword="null"/> when movement must halt
        /// (an <see cref="EndNode"/> was reached or the topology is inconsistent).
        /// </returns>
        private static bool? TryCrossNodeBoundary(TrackDatabase trackDatabase, ref VectorNode node, ref int sectionIndex, ref double sectionOffset, bool atEnd)
            => TryCrossNodeBoundary(trackDatabase, ref node, ref sectionIndex, ref sectionOffset, atEnd, false);

        private static bool? TryCrossNodeBoundary(TrackDatabase trackDatabase, ref VectorNode node, ref int sectionIndex, ref double sectionOffset, bool atEnd, bool useDefaultSwitchRoutes)
        {
            if (trackDatabase == null)
                return null;

            // VectorNode owns exactly two connectors: [0] = start end, [1] = finish end.
            ImmutableArray<TrackNodeConnector> ownConnectors = trackDatabase.TrackNodeConnectors[node.NodeIndex].TrackNodeConnectors;
            TrackNodeConnector exitConnector = atEnd ? ownConnectors[1] : ownConnectors[0];
            TrackNodeBase neighbor = trackDatabase.TrackNodes[exitConnector.Link];

            if (neighbor is EndNode)
                return null;    // sectionOffset already pinned to the boundary by the caller; remaining is preserved for the caller to return as unconsumed.

            if (neighbor is not JunctionNode junctionNode)
                return null;

            // Find which connector of the junction links back to our current VectorNode.
            TrackNodeConnectorIndex junctionConnectors = trackDatabase.TrackNodeConnectors[junctionNode.NodeIndex];
            int incomingIdx = -1;
            for (int i = 0; i < junctionConnectors.TrackNodeConnectors.Length; i++)
            {
                if (junctionConnectors.TrackNodeConnectors[i].Link == node.NodeIndex)
                {
                    incomingIdx = i;
                    break;
                }
            }

            if (incomingIdx < 0)
            {
                if (useDefaultSwitchRoutes)
                    throw new InvalidOperationException($"Native junction {junctionNode.NodeIndex} has no reciprocal end for rail node {node.NodeIndex}.");
                return null;
            }

            TrackNodeConnector outgoing;
            if (incomingIdx < junctionConnectors.InboundCount)
            {
                // Arrived from the stem → select the active branch (OutPin).
                int switchState = useDefaultSwitchRoutes ? junctionNode.MainRoute :
                    TrackWorld.Instance.SwitchStates.TryGetValue(junctionNode.NodeIndex, out int state) ? state : 0;
                ReadOnlySpan<TrackNodeConnector> outPins = junctionConnectors.OutConnectors;
                if ((uint)switchState >= (uint)outPins.Length)
                    switchState = 0;
                outgoing = outPins[switchState];
            }
            else
            {
                // Arrived from a branch → always exit through the stem.
                ReadOnlySpan<TrackNodeConnector> inPins = junctionConnectors.InConnectors;
                if (inPins.IsEmpty)
                    return null;
                outgoing = inPins[0];
            }

            if (trackDatabase.TrackNodes[outgoing.Link] is not VectorNode nextNode)
                return null;

            if (useDefaultSwitchRoutes)
            {
                int entryPin = outgoing.Direction == TrackDirection.Reverse ? 0 : 1;
                if (trackDatabase.TrackNodeConnectors[nextNode.NodeIndex].TrackNodeConnectors[entryPin].Link != junctionNode.NodeIndex)
                    throw new InvalidOperationException($"Native junction {junctionNode.NodeIndex} does not link to the reciprocal end of rail node {nextNode.NodeIndex}.");
            }

            node = nextNode;

            if (outgoing.Direction == TrackDirection.Reverse)
            {
                // The new node's START is at this junction: enter from section 0 and move forward.
                sectionIndex = 0;
                sectionOffset = 0.0;
                return true;
            }
            else
            {
                // The new node's END is at this junction: enter from the last section and move in reverse.
                sectionIndex = nextNode.VectorSections.Length - 1;
                sectionOffset = TrackWorld.Instance.SectionLength(nextNode, sectionIndex);
                return false;
            }
        }

        /// <summary>
        /// Projects <paramref name="query"/> onto the section geometry
        /// <see cref="WorldLocation"/> and the offset in metres from the section start.
        /// </summary>
        private static (WorldLocation snapped, double offset) SnapToSection(in WorldLocation query, VectorSectionNode section, SectionGeometry sectionGeometry, TrackDataBaseType databaseType)
        {
            bool usePlacedGeometry = databaseType == TrackDataBaseType.Rail && sectionGeometry.HasTiltedPlacement;
            if (usePlacedGeometry && query.Location.Y != 0)
            {
                double placedOffset = sectionGeometry.ProjectOntoPlacedSection(section.Location, query);
                return (sectionGeometry.EvaluatePlacedLocation(section.Location, placedOffset), placedOffset);
            }

            // A location without elevation still selects track by the existing plan geometry.
            (WorldLocation point, double offset) = SnapToPlanSection(query, section, sectionGeometry);
            if (usePlacedGeometry)
                offset = Math.Clamp(offset, 0, sectionGeometry.Length);
            return (point, offset);
        }

        private static (WorldLocation snapped, double offset) SnapToPlanSection(in WorldLocation query, VectorSectionNode section, SectionGeometry geometry)
            => geometry.Curved ? SnapToCurvedSection(section, geometry, query) : SnapToStraightSection(section.Location, section.EndLocation, query);

        private static WorldLocation ApplyPlacedLocation(SectionGeometry geometry, double offset, in WorldLocation planarLocation, TrackDataBaseType databaseType)
        {
            return databaseType == TrackDataBaseType.Rail && geometry.HasTiltedPlacement
                ? geometry.EvaluatePlacedLocation(geometry.Node.VectorSections[geometry.SectionIndex].Location, Math.Clamp(offset, 0, geometry.Length))
                : planarLocation;
        }

        private static WorldLocation ComputeTravellerLocation(TrackWorld world, VectorNode node, int index, double offset, TrackDataBaseType databaseType)
        {
            VectorSectionNode section = node.VectorSections[index];
            return databaseType == TrackDataBaseType.Rail
                && world.SectionGeometry.TryGetValue(section, out SectionGeometry geometry)
                && geometry.HasTiltedPlacement
                ? geometry.EvaluatePlacedLocation(section.Location, Math.Clamp(offset, 0, geometry.Length))
                : world.ComputeSectionLocation(section, offset);
        }

        /// <summary>
        /// Snaps <paramref name="query"/> onto the straight line segment [<paramref name="start"/>, <paramref name="end"/>].
        /// </summary>
        private static (WorldLocation snapped, double offset) SnapToStraightSection(in WorldLocation start, in WorldLocation end, in WorldLocation query)
        {
            Vector3 d = WorldLocation.GetDistanceVector(start, end);   // end − start
            Vector3 q = WorldLocation.GetDistanceVector(start, query); // query − start
            double dX = d.X, dY = d.Y, dZ = d.Z;
            double lenSq = dX * dX + dY * dY + dZ * dZ;
            if (lenSq <= 0.0)
                return (start, 0.0);
            double dot = (double)q.X * dX + (double)q.Y * dY + (double)q.Z * dZ;
            if (dot <= 0.0)
                return (start, 0.0);
            if (dot >= lenSq)
                return (end, Math.Sqrt(lenSq));
            double offset = dot / Math.Sqrt(lenSq);
            return (WorldLocation.PointAlongDirection(start, end, offset), offset);
        }

        private static (WorldLocation snapped, double offset) SnapToCurvedSection(VectorSectionNode section, SectionGeometry geom, in WorldLocation query)
        {
            Vector3 qFromCenter = WorldLocation.GetDistanceVector(geom.ArcCenter, query);
            double dotU = (double)qFromCenter.X * geom.U.X + (double)qFromCenter.Y * geom.U.Y + (double)qFromCenter.Z * geom.U.Z;
            double dotV = (double)qFromCenter.X * geom.V.X + (double)qFromCenter.Y * geom.V.Y + (double)qFromCenter.Z * geom.V.Z;
            double angular = Math.Clamp(Math.Atan2(dotV, dotU), 0.0, Math.Abs(geom.ArcAngle));
            double arcLengthMetres = angular * geom.Radius;
            return (WorldLocation.PointAlongArc(section.Location, section.EndLocation, geom.ArcAngle, geom.Radius, arcLengthMetres), arcLengthMetres);
        }

    }
}

