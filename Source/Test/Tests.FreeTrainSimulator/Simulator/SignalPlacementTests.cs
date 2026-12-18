using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Signalling;

namespace Tests.FreeTrainSimulator.Simulator
{
    [TestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public class SignalPlacementTests
    {
        public TestContext TestContext { get; set; }

        private static readonly int[] expectedArray02 = new[] { 0, 2 };
        private static readonly int[] expectedArray012 = new[] { 0, 1, 2 };

        [TestMethod]
        [DataRow(0f, true)]
        [DataRow(0.99f, true)]
        [DataRow(1.01f, true)]
        [DataRow(2f, true)]
        [DataRow(2.49f, true)]
        [DataRow(2.5f, false)]
        [DataRow(2.51f, false)]
        [DataRow(20f, false)]
        public async Task RouteSpeedpostPlacementUsesWiderToleranceWithoutAliasingOtherSignals(float lateralOffset, bool placed)
        {
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            TrackDatabase database = fixture.Track.TrackDatabase with
            {
                TrackItems = ImmutableArray.Create<global::FreeTrainSimulator.Models.Track.TrackItemBase>(
                    Speedpost(0, -80, 0), Speedpost(1, -50, lateralOffset), Speedpost(2, -20, 0)),
                TrackItemSelectors = ImmutableDictionary<int, TrackItemIndex>.Empty.Add(1,
                    new TrackItemIndex { TrackItems = [0, 1, 2] }),
            };
            _ = await fixture.CreateSimulator(fixture.Track with { TrackDatabase = database }, false, TestContext.CancellationToken).ConfigureAwait(false);
            VectorNode node = (VectorNode)TrackWorld.Instance.TrackDatabase.TrackNodes[1];

            TrackTraveller? defaultTraveller = TrackTraveller.InitializeTraveller(SyntheticPathFixture.Location(-50, lateralOffset), node, TrackDirection.Reverse);
            SignalEnvironment environment = new SignalEnvironment(false, TestContext.CancellationToken);

            Assert.AreEqual(lateralOffset < 1, defaultTraveller.HasValue, "General traveller snapping must retain its 1 m limit.");
            Assert.HasCount(placed ? 3 : 2, environment.Signals);
            Assert.AreSequenceEqual(placed ? expectedArray012 : expectedArray02, environment.Signals.SelectMany(signal => signal.SignalHeads).Select(head => head.TDBIndex).ToArray());
            Dictionary<int, int> lookup = (Dictionary<int, int>)typeof(SignalEnvironment).GetProperty("TrackItemSignalIndex", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(environment);
            Assert.AreEqual(placed ? 1 : -1, lookup[1]);
            foreach (Signal signal in environment.Signals)
            {
                Assert.AreEqual(signal.Index, lookup[signal.SignalHeads.Single().TDBIndex]);
                Assert.IsGreaterThan(0, signal.TrackCircuitIndex);
            }
        }

        [TestMethod]
        [DataRow(0.0)]
        [DataRow(-1.0)]
        [DataRow(double.NaN)]
        [DataRow(double.PositiveInfinity)]
        [DataRow(double.NegativeInfinity)]
        public void ExplicitPlacementToleranceRejectsInvalidLimits(double tolerance)
        {
            VectorNode node = new VectorNode(WorldLocation.None, Tile.Zero, WorldLocation.None);

            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => TrackTraveller.InitializeTraveller(WorldLocation.None, node, TrackDirection.Ahead, TrackDataBaseType.Rail, tolerance));
        }

        private static SpeedpostTrackItem Speedpost(int index, float x, float offset)
        {
            return new SpeedpostTrackItem(SyntheticPathFixture.Location(x, offset))
            {
                TrackItemIndex = index,
                NodeIndex = 1,
                SpeedValue = 30,
                SpeedpostType = SpeedpostType.Passenger | SpeedpostType.Freight | SpeedpostType.Metric,
            };
        }
    }
}
