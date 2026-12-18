using System;
using System.Collections.Immutable;
using System.Reflection;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Xna;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

namespace Tests.FreeTrainSimulator.Runtime.Track
{
    [TestClass]
    public class TrackWorldTests
    {
        [TestMethod]
        public void NearestTrackDistanceWhenPointProjectsBeyondSectionUsesEndpointDistance()
        {
            VectorSectionNode section = CreateSection(new Vector3(0, 0, 100));
            TrackWorld trackWorld = CreateTrackWorldWithSection(section, new TrackSection() { SectionIndex = 1, Gauge = 1.435f, Length = 100 });

            TrackDistanceDiagnostic diagnostic = trackWorld.NearestTrackDistance(new PointD(Tile.TileSize + 10, 100));

            Assert.IsNotNull(diagnostic);
            Assert.AreEqual(1, diagnostic.TrackNodeIndex);
            Assert.AreEqual(0, diagnostic.TrackVectorSectionIndex);
            Assert.AreEqual(10, diagnostic.DistanceMeters, 0.001);
        }

        [TestMethod]
        public void NearestTrackDistanceWhenPointOnCurvedArcIsNearZero()
        {
            // Heading 0, +90deg arc, radius 100 => tangent end at (100, 100) in (X, Z).
            VectorSectionNode section = CreateSection(new Vector3(100, 0, 100));
            TrackWorld trackWorld = CreateTrackWorldWithSection(section,
                new TrackSection() { SectionIndex = 1, Gauge = 1.435f, Curved = true, Radius = 100, Angle = 90, Length = (float)(100 * Math.PI / 2) });

            // A point exactly on the arc (midpoint along the section).
            WorldLocation onArc = trackWorld.ComputeSectionLocation(section, 100 * Math.PI / 4);

            TrackDistanceDiagnostic diagnostic = trackWorld.NearestTrackDistance(PointD.FromWorldLocation(onArc));

            Assert.IsNotNull(diagnostic);
            Assert.AreEqual(0, diagnostic.DistanceMeters, 0.1);
        }

        [TestMethod]
        public void NearestTrackDistanceWhenPointOnNegativeAngleCurvedArcIsNearZero()
        {
            // Right-hand curve: heading 0, -90deg arc, radius 100 => tangent end at (-100, 100) in (X, Z).
            // Regression: the U/V arc basis always sweeps 0..+absArc, so the in-arc test must not branch on
            // the (negative) ArcAngle sign, otherwise on-arc points are rejected and fall back to endpoint distance.
            VectorSectionNode section = CreateSection(new Vector3(-100, 0, 100));
            TrackWorld trackWorld = CreateTrackWorldWithSection(section,
                new TrackSection() { SectionIndex = 1, Gauge = 1.435f, Curved = true, Radius = 100, Angle = -90, Length = (float)(100 * Math.PI / 2) });

            // A point exactly on the arc (midpoint along the section).
            WorldLocation onArc = trackWorld.ComputeSectionLocation(section, 100 * Math.PI / 4);

            TrackDistanceDiagnostic diagnostic = trackWorld.NearestTrackDistance(PointD.FromWorldLocation(onArc));

            Assert.IsNotNull(diagnostic);
            Assert.AreEqual(0, diagnostic.DistanceMeters, 0.1);
        }

        [TestMethod]
        [DataRow(-0.02f)]
        [DataRow(0.02f)]
        public void TravellerFollowsGradeAcrossConsecutiveStraightSections(float pitch)
        {
            Tile tile = new Tile(1, 0);
            WorldLocation start = new WorldLocation(tile, new Vector3(0, 40, 1000));
            Vector3 direction = new Vector3(pitch, 0, 0);
            Vector3 forward = new Vector3(0, -MathF.Sin(pitch), MathF.Cos(pitch));
            WorldLocation seam = new WorldLocation(tile, start.Location + 100 * forward, true);
            VectorSectionNode first = new VectorSectionNode(start, tile, direction,
                new WorldLocation(tile, start.Location + 100 * Vector3.UnitZ, true)) { NodeIndex = 1 };
            VectorSectionNode next = new VectorSectionNode(seam, seam.Tile, direction,
                new WorldLocation(seam.Tile, seam.Location + 100 * Vector3.UnitZ, true)) { NodeIndex = 1 };
            TrackWorld world = CreateTrackWorld(ImmutableArray.Create(first, next), new TrackSection { SectionIndex = 1, Length = 100 });
            VectorNode node = (VectorNode)world.TrackDatabase.TrackNodes[1];

            TrackTraveller before = TrackTraveller.InitializeTraveller(node, 0, 99.75, TrackDirection.Ahead);
            TrackTraveller after = before.Move(0.5f);
            Assert.AreEqual(1, after.SectionIndex);
            Assert.AreEqual(0.25, after.SectionOffset, 0.0001);
            Vector3 acrossSeam = WorldLocation.GetDistanceVector(before.Location, after.Location);
            Assert.IsLessThan(0.001f, Vector3.Distance(0.5f * forward, acrossSeam));
            Assert.IsLessThan(0.001, WorldLocation.GetDistanceSquared(before.Location, after.Reverse().Move(0.5f).Location));
            Assert.AreEqual(40f, world.ComputeSectionLocation(first, 50).Location.Y);
            WorldLocation expectedMidpoint = new WorldLocation(tile, start.Location + 50 * forward, true);
            TrackTraveller? snapped = TrackTraveller.InitializeTraveller(expectedMidpoint, node);
            Assert.IsTrue(snapped.HasValue);
            Assert.AreEqual(50, snapped.Value.SectionOffset, 0.001);
        }

        [TestMethod]
        public void PathAnchorOnSteepGradeKeepsPlanProjectionButPlacesTravellerOnRail()
        {
            Tile tile = new Tile(1, 0);
            WorldLocation start = new WorldLocation(tile, new Vector3(0, 40, 0));
            WorldLocation end = new WorldLocation(tile, new Vector3(0, 40, 100));
            VectorSectionNode section = new VectorSectionNode(start, tile, new Vector3(-0.04f, 0, 0), end) { NodeIndex = 1 };
            TrackWorld world = CreateTrackWorldWithSection(section, new TrackSection { SectionIndex = 1, Length = 100 });
            VectorNode node = (VectorNode)world.TrackDatabase.TrackNodes[1];
            WorldLocation anchor = world.ComputeSectionLocation(section, 50);

            Assert.IsFalse(TrackTraveller.InitializeTraveller(anchor, node).HasValue);
            TrackTraveller? traveller = TrackTraveller.InitializeFromPathAnchor(anchor, node, TrackDirection.Ahead, out double error);
            Assert.IsTrue(traveller.HasValue);
            Assert.AreEqual(0, error, 0.000001);
            Assert.AreEqual(50, traveller.Value.SectionOffset, 0.000001);
            Assert.AreEqual(40 + 50 * Math.Sin(0.04), traveller.Value.Location.Location.Y, 0.0001);
        }

        [TestMethod]
        [DataRow(35f)]
        [DataRow(-35f)]
        public void TravellerOnTiltedCurveMatchesLegacyPlacementAndSnapsToSameOffset(float angleDegrees)
        {
            const float Radius = 120f;
            float angle = MathHelper.ToRadians(angleDegrees);
            float length = Radius * MathF.Abs(angle);
            Vector3 direction = new Vector3(-0.04f, 0.6f, 0.08f);
            Tile tile = new Tile(1, 0);
            WorldLocation start = new WorldLocation(tile, new Vector3(5, 65, 20));
            InterpolateHelper.InterpolateAlongCurveLine(Vector3.Zero, -MathF.Sign(angle) * Radius * Vector3.Left,
                Matrix.CreateRotationY(-angle), new Vector3(0, direction.Y, 0), out _, out Vector3 flatEnd);
            flatEnd.Z = -flatEnd.Z;
            VectorSectionNode section = new VectorSectionNode(start, tile, direction,
                new WorldLocation(tile, start.Location + flatEnd, true)) { NodeIndex = 1 };
            TrackWorld world = CreateTrackWorldWithSection(section,
                new TrackSection { SectionIndex = 1, Length = length, Curved = true, Radius = Radius, Angle = angleDegrees });
            VectorNode node = (VectorNode)world.TrackDatabase.TrackNodes[1];

            float sampleOffset = length * 0.6f;
            InterpolateHelper.InterpolateAlongCurveLine(Vector3.Zero, -MathF.Sign(angle) * Radius * Vector3.Left,
                Matrix.CreateRotationY(-angle * 0.6f), direction, out _, out Vector3 expectedDelta);
            expectedDelta.Z = -expectedDelta.Z;
            WorldLocation expected = new WorldLocation(tile, start.Location + expectedDelta, true);
            TrackTraveller actual = TrackTraveller.InitializeTraveller(node, 0, 0, TrackDirection.Ahead).Move(sampleOffset);
            Assert.IsLessThan(0.000001, WorldLocation.GetDistanceSquared(expected, actual.Location));
            TrackTraveller? snapped = TrackTraveller.InitializeTraveller(expected, node);
            Assert.IsTrue(snapped.HasValue);
            Assert.AreEqual(sampleOffset, snapped.Value.SectionOffset, 0.001);
        }

        private static VectorSectionNode CreateSection(Vector3 storedEnd)
        {
            WorldLocation start = new WorldLocation(new Tile(1, 0), Vector3.Zero);
            WorldLocation end = new WorldLocation(new Tile(1, 0), storedEnd);
            // Direction.Y == 0 -> heading toward +Z.
            return new VectorSectionNode(start, new Tile(1, 0), Vector3.Zero, end)
            {
                NodeIndex = 1,
            };
        }

        private static TrackWorld CreateTrackWorldWithSection(VectorSectionNode section, TrackSection trackSection)
            => CreateTrackWorld(ImmutableArray.Create(section), trackSection);

        private static TrackWorld CreateTrackWorld(ImmutableArray<VectorSectionNode> sections, TrackSection trackSection)
        {
            VectorNode vectorNode = new VectorNode(sections[0].Location, sections[0].Location.Tile, sections[^1].EndLocation)
            {
                NodeIndex = 1,
                VectorSections = sections,
            };
            VectorNode filler = CreateFillerVectorNode();
            TrackDatabase trackDatabase = new TrackDatabase()
            {
                TrackNodes = ImmutableArray.Create<TrackNodeBase>(filler, vectorNode),
                TrackNodeConnectors = ImmutableArray.Create(new TrackNodeConnectorIndex(), new TrackNodeConnectorIndex()),
            };
            InitializeTrackDatabase(trackDatabase);
            TrackModel trackModel = new TrackModel()
            {
                TrackDatabase = trackDatabase,
            };
            TrackSectionModel trackSectionModel = new TrackSectionModel()
            {
                TrackSections = ImmutableDictionary<int, TrackSection>.Empty.Add(1, trackSection),
            };

            return TrackWorld.Initialize(null, trackModel, trackSectionModel);
        }

        private static VectorNode CreateFillerVectorNode()
        {
            WorldLocation start = new WorldLocation(new Tile(1, 0), new Vector3(0, 0, -500));
            WorldLocation end = new WorldLocation(new Tile(1, 0), new Vector3(0, 0, -400));
            VectorSectionNode section = new VectorSectionNode(start, new Tile(1, 0), Vector3.Zero, end)
            {
                NodeIndex = 1,
            };

            return new VectorNode(start, new Tile(1, 0), end)
            {
                NodeIndex = 0,
                VectorSections = ImmutableArray.Create(section),
            };
        }

        private static void InitializeTrackDatabase(TrackDatabase trackDatabase)
        {
            typeof(TrackDatabase).GetMethod("OnSerializing", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(trackDatabase, null);
            typeof(TrackDatabase).GetMethod("OnSerialized", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(trackDatabase, null);
        }
    }
}
