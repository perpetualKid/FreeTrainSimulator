using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Common.Xna;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Signalling;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Simulation;
using FreeTrainSimulator.Simulation.Explore;
using FreeTrainSimulator.Simulation.Commanding.Journaling;
using FreeTrainSimulator.Simulation.Commanding.Operations;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Tests.FreeTrainSimulator.Simulator;

namespace Tests.FreeTrainSimulator.Runtime
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RuntimeDataResolverTests
    {
        private static readonly ExploreDriveRates pilotRates = new ExploreDriveRates { TractionAcceleration = 2, BrakeDeceleration = 2 };
        private TrackWorld previousWorld;
        private RuntimeDataResolver previousResolver;
        private RuntimeDataResolver publishedResolver;

        [TestInitialize]
        public async Task InitializeAsync()
        {
            previousWorld = TrackWorld.Instance;
            previousResolver = RuntimeDataResolver.Instance;
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            publishedResolver = await RuntimeDataResolver.PrepareAsync(route, true, null, CancellationToken.None).ConfigureAwait(false);
            publishedResolver.Publish();
        }

        [TestCleanup]
        public void Cleanup()
        {
            _ = GameService<TrackWorld>.Set(null, previousWorld);
            _ = GameService<RuntimeDataResolver>.Set(null, previousResolver);
        }

        [TestMethod]
        public async Task PrepareAsyncLeavesBothPublishedServicesUnchanged()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);

            _ = await RuntimeDataResolver.PrepareAsync(route, false, null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual((publishedResolver.TrackWorld, publishedResolver), (TrackWorld.Instance, RuntimeDataResolver.Instance));
        }

        [TestMethod]
        public async Task PrepareAsyncBuildsRailAndRoadGeometryFromNativeModels()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);

            RuntimeDataResolver prepared = await RuntimeDataResolver.PrepareAsync(route, true, null, CancellationToken.None).ConfigureAwait(false);

            Assert.HasCount(2, prepared.TrackWorld.SectionGeometry);
        }

        [TestMethod]
        public async Task SimulationRoutePublishesNativeGeometryAndRejectsASecondStart()
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = await CreateRouteAsync(CreateJunctionDatabase()).ConfigureAwait(false);

            SimulationRoute first = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);

            Assert.AreSame(route, first.Route);
            Assert.AreEqual(route.Id, first.TrackSections.Id);
            Assert.AreEqual(route.Id, first.SignalConfiguration.Id);
            Assert.HasCount(4, first.TrackWorld.SectionGeometry);
            foreach (SectionGeometry geometry in first.TrackWorld.SectionGeometry.Values)
            {
                Assert.IsTrue(geometry.HasGeometry);
                Assert.AreEqual(100.0, geometry.Length);
            }
            Assert.AreSame(first.TrackWorld, TrackWorld.Instance);
            _ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
                SimulationRoute.StartAsync(route, TestContext.CancellationToken)).ConfigureAwait(false);
            Assert.AreSame(first.TrackWorld, TrackWorld.Instance);
            Assert.AreSame(publishedResolver, RuntimeDataResolver.Instance);
        }

        [TestMethod]
        public async Task SimulationRouteTravellersUseTheActiveWorldSwitch()
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = await CreateRouteAsync(CreateJunctionDatabase()).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);
            const int junction = 4;
            simulation.TrackWorld.SwitchStates[junction] = 0;

            TrackTraveller? placement = TrackTraveller.InitializeTraveller(At(0, 90));
            Assert.IsNotNull(placement, "Expected a placement on the stem in the active world.");
            TrackTraveller stem = placement.Value;
            Assert.AreEqual(junction, stem.NextJunction()?.Junction.NodeIndex);

            TrackTraveller main = stem.Move(20);
            Assert.AreEqual((2, TrackDirection.Ahead), (main.TrackNodeIndex, main.Direction));
            Assert.AreEqual(10.0, main.SectionOffset, 0.001);
            TrackTraveller? unselectedBranch = TrackTraveller.InitializeTraveller(At(10, 100));
            Assert.IsNotNull(unselectedBranch, "Expected placement on the unselected branch.");
            Assert.IsNull(stem.DistanceTo(unselectedBranch.Value));
            Assert.IsTrue(unselectedBranch.Value.IsTrailingMisalignedSwitch(out JunctionNode misaligned));
            Assert.AreEqual(junction, misaligned.NodeIndex);

            simulation.TrackWorld.SwitchStates[junction] = 1;
            TrackTraveller branch = stem.Move(20);
            Assert.AreEqual((3, TrackDirection.Reverse), (branch.TrackNodeIndex, branch.Direction));
            Assert.AreEqual(90.0, branch.SectionOffset, 0.001);
            Assert.AreEqual(10f, branch.Location.Location.X, 0.001f);
            Assert.AreEqual(100f, branch.Location.Location.Z, 0.001f);
            Assert.AreEqual(100.0, branch.VectorNodeLength, 0.001);
            Assert.AreEqual(10.0, branch.VectorNodeOffset, 0.001);
            Assert.IsFalse(branch.IsNearEndOfTrack());
            Assert.AreEqual(20f, stem.DistanceTo(branch) ?? float.NaN, 0.001f, "Exact traveller distance.");
            Assert.AreEqual(20f, stem.DistanceTo(At(10, 100)) ?? float.NaN, 0.001f, "Location distance.");
            Assert.AreEqual(20f, stem.DistanceTo(At(10, 100), branch.CurrentNode) ?? float.NaN, 0.001f, "Node-restricted distance.");

            TrackTraveller? next = stem.AdvanceToNextSection();
            Assert.IsNotNull(next, "Expected the next section on the selected branch.");
            TrackTraveller entry = next.Value;
            Assert.AreEqual((3, TrackDirection.Reverse), (entry.TrackNodeIndex, entry.Direction));
            Assert.AreEqual(100.0, entry.SectionOffset, 0.001);
            Assert.IsFalse(branch.Reverse().IsTrailingMisalignedSwitch(out _));
            TrackTraveller returned = branch.Move(-20);
            Assert.AreEqual((1, TrackDirection.Ahead), (returned.TrackNodeIndex, returned.Direction));
            Assert.AreEqual(90.0, returned.SectionOffset, 0.001);
            TrackTraveller stopped = branch.Move(200);
            Assert.AreEqual(3, stopped.TrackNodeIndex);
            Assert.AreEqual(0.0, stopped.SectionOffset, 0.001);
            Assert.IsTrue(stopped.IsNearEndOfTrack());
            Assert.IsNull(stopped.AdvanceToNextSection());

            Assert.AreSame(simulation.TrackWorld, TrackWorld.Instance);
        }

        [TestMethod]
        public async Task ExploreDrivesBrakesAndReplaysCapturedHistory()
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = await CreateRouteAsync(CreateJunctionDatabase(1)).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);
            ExploreSession session = simulation.StartExplore(CreateExploreStart(), pilotRates);
            simulation.TrackWorld.SwitchStates[4] = 0;
            Assert.ThrowsExactly<InvalidOperationException>(() => simulation.StartExplore(session.Start, pilotRates));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => session.ApplyControls(new DrivingControls { Brake = double.NaN }));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => session.Step(TimeSpan.Zero));
            Assert.IsEmpty(session.CaptureRecording().Operations);

            session.ApplyControls(new DrivingControls { Brake = 1 });
            session.ApplyControls(new DrivingControls { Traction = 1 });
            session.Step(TimeSpan.FromSeconds(5));
            ExploreState crossing = session.Observe();
            Assert.AreEqual((TimeSpan.FromSeconds(5), 3, TrackDirection.Reverse), (crossing.Clock, crossing.NodeIndex, crossing.Direction));
            Assert.AreEqual(10.0, crossing.Speed);
            Assert.AreEqual(85.0, crossing.SectionOffset, 0.001);
            Assert.IsFalse(crossing.AtTrackLimit);

            session.ApplyControls(new DrivingControls { Traction = 1, Brake = 1 });
            session.Step(TimeSpan.FromSeconds(6));
            ExploreState stopped = session.Observe();
            Assert.AreEqual(TimeSpan.FromSeconds(11), stopped.Clock);
            Assert.AreEqual(0.0, stopped.Speed);
            Assert.AreEqual(60.0, stopped.SectionOffset, 0.001);
            Assert.IsFalse(stopped.AtTrackLimit);

            ExploreRecording recording = session.CaptureRecording();
            Assert.HasCount(5, recording.Operations);
            Assert.AreEqual(recording.Operations[0].Clock, recording.Operations[1].Clock);
            Assert.IsTrue(await NativeTestIsolation.InvokeAsync(typeof(RuntimeDataResolverTests), nameof(ReplayCapturedExploreAsync),
                [route.Id, recording, new[] { crossing, stopped }, true], TestContext).ConfigureAwait(false));
            Assert.IsTrue(await NativeTestIsolation.InvokeAsync(typeof(RuntimeDataResolverTests), nameof(ReplayCapturedExploreAsync),
                [route.Id, recording, Array.Empty<ExploreState>(), false], TestContext).ConfigureAwait(false));
        }

        [TestMethod]
        [DataRow(2.5)]
        [DataRow(5.0)]
        public async Task ExploreFollowsPersistedPathRatherThanDefaultAndStopsAtPathEnd(double coastingSeconds)
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = await CreateRouteAsync(CreateJunctionDatabase(0)).ConfigureAwait(false);
            const string pathId = "diverging";
            PathModel path = await SaveDivergingPathAsync(route, pathId, 40).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);
            await route.Save(path with
            {
                Id = "draft",
                PathNodes = path.PathNodes.SetItem(1, path.PathNodes[1] with { NodeType = PathNodeType.Via }),
            }, TestContext.CancellationToken).ConfigureAwait(false);
            await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
                simulation.StartExploreAsync("../diverging", 2, 2, TestContext.CancellationToken)).ConfigureAwait(false);
            InvalidDataException draftError = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                simulation.StartExploreAsync("draft", 2, 2, TestContext.CancellationToken)).ConfigureAwait(false);
            Assert.Contains("authored end", draftError.Message);
            ExploreSession session = await simulation.StartExploreAsync(pathId, 2, 2, TestContext.CancellationToken).ConfigureAwait(false);
            Assert.AreEqual((1, TrackDirection.Ahead), (session.Start.NodeIndex, session.Start.Direction));
            Assert.AreEqual(90.0, session.Start.SectionOffset, 0.001);

            session.ApplyControls(new DrivingControls { Traction = 1 });
            session.Step(TimeSpan.FromSeconds(5));
            ExploreState crossing = session.Observe();
            Assert.AreEqual((3, TrackDirection.Reverse), (crossing.NodeIndex, crossing.Direction));
            Assert.AreEqual(85.0, crossing.SectionOffset, 0.001);
            Assert.AreEqual(10.0, crossing.Speed);
            Assert.IsFalse(crossing.AtTrackLimit);

            session.ApplyControls(default);
            session.Step(TimeSpan.FromSeconds(coastingSeconds));
            ExploreState stopped = session.Observe();
            Assert.AreEqual((TimeSpan.FromSeconds(5 + coastingSeconds), 3, TrackDirection.Reverse), (stopped.Clock, stopped.NodeIndex, stopped.Direction));
            Assert.AreEqual(60.0, stopped.SectionOffset, 0.001);
            Assert.AreEqual(0.0, stopped.Speed);
            Assert.IsTrue(stopped.AtTrackLimit);
            Assert.AreEqual(0, simulation.TrackWorld.SwitchStates[4]);

            ExploreRecording recording = session.CaptureRecording();
            Assert.IsTrue(await NativeTestIsolation.InvokeAsync(typeof(RuntimeDataResolverTests), nameof(ReplayCapturedExploreAsync), [route.Id, recording, new[] { crossing, stopped }, true], TestContext).ConfigureAwait(false));
            Assert.IsTrue(await NativeTestIsolation.InvokeAsync(typeof(RuntimeDataResolverTests), nameof(ReplayCapturedExploreAsync), [route.Id, recording, Array.Empty<ExploreState>(), false], TestContext).ConfigureAwait(false));
        }

        private Task<PathModel> SaveDivergingPathAsync(RouteModel route, string pathId, float branchEndpoint) => route.Save(new PathModel
        {
            Id = pathId,
            PathNodes = ImmutableArray.Create(
                new PathNode(At(0, 90)) { NodeType = PathNodeType.Start, NodeIndex = 1, NextMainNode = 1, NextSidingNode = -1 },
                new PathNode(At(branchEndpoint, 100)) { NodeType = PathNodeType.End, NodeIndex = 3, NextMainNode = -1, NextSidingNode = -1 }),
        }, TestContext.CancellationToken);

        internal async Task ReplayCapturedExploreAsync(string routeId, ExploreRecording recording, ExploreState[] expected, bool matchingTrack)
        {
            Assert.IsNull(TrackWorld.Instance);
            string pathId = recording.Start.PathId;
            RouteModel route = await CreateRouteAsync(CreateJunctionDatabase(pathId == null && matchingTrack ? 1 : 0), routeId).ConfigureAwait(false);
            if (pathId != null)
                await SaveDivergingPathAsync(route, pathId, matchingTrack ? 40 : 50).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);
            if (!matchingTrack)
            {
                InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    simulation.StartExploreReplayAsync(recording, TestContext.CancellationToken)).ConfigureAwait(false);
                Assert.Contains("different native rail definitions", error.Message);
                ExploreSession fresh = pathId == null ? simulation.StartExplore(recording.Start, recording.PilotRates)
                    : await simulation.StartExploreAsync(pathId, 2, 2, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.AreEqual(TimeSpan.Zero, fresh.Observe().Clock);
                return;
            }
            ExploreSession session = await simulation.StartExploreReplayAsync(recording, TestContext.CancellationToken).ConfigureAwait(false);
            int step = 0;
            foreach (ExploreOperation operation in recording.Operations)
            {
                session.Replay(operation);
                if (operation.StepDuration.HasValue)
                {
                    Assert.AreEqual(expected[step], session.Observe(), $"Replay step {step}");
                    step++;
                }
            }
            Assert.AreEqual(expected.Length, step);
            CollectionAssert.AreEqual(recording.Operations.ToArray(), session.CaptureRecording().Operations.ToArray());
        }

        [TestMethod]
        [DataRow(2)]
        [DataRow(3)]
        public async Task ExploreStopsAtTrackLimitWithoutCarryingSpeed(int seconds)
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = await CreateRouteAsync(CreateJunctionDatabase()).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);
            ExploreSession session = simulation.StartExplore(CreateExploreStart() with { NodeIndex = 2, SectionOffset = 96 }, pilotRates);
            TrackTraveller position = TrackTraveller.InitializeTraveller((VectorNode)simulation.TrackWorld.TrackNodeByIndex(2), 0, 96);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => position.Move(double.NaN, out _));
            _ = position.Move(seconds * seconds, out double untraveledDistance);
            Assert.AreEqual(seconds * seconds - 4.0, untraveledDistance);
            session.ApplyControls(new DrivingControls { Traction = 1 });
            session.Step(TimeSpan.FromSeconds(seconds));

            ExploreState stopped = session.Observe();
            Assert.AreEqual(TimeSpan.FromSeconds(seconds), stopped.Clock);
            Assert.AreEqual(2, stopped.NodeIndex);
            Assert.AreEqual(100.0, stopped.SectionOffset);
            Assert.AreEqual(0.0, stopped.Speed);
            Assert.IsTrue(stopped.AtTrackLimit);
            session.Step(TimeSpan.FromSeconds(1));
            Assert.AreEqual(stopped with { Clock = TimeSpan.FromSeconds(seconds + 1) }, session.Observe());
        }

        private static ExploreStart CreateExploreStart() => new ExploreStart
        {
            NodeIndex = 1,
            SectionIndex = 0,
            SectionOffset = 90,
            Direction = TrackDirection.Ahead,
        };

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ExploreRejectsJunctionDepartureWithoutReciprocalVectorEnd(bool missingBacklink)
        {
            _ = GameService<TrackWorld>.Set(null, null);
            TrackDatabase database = CreateJunctionDatabase(1);
            TrackNodeConnectorIndex junction = database.TrackNodeConnectors[4];
            ImmutableArray<TrackNodeConnector> pins = junction.TrackNodeConnectors;
            database = database with
            {
                TrackNodeConnectors = database.TrackNodeConnectors.SetItem(4, junction with
                {
                    TrackNodeConnectors = missingBacklink ? pins.SetItem(0, pins[0] with { Link = 2 })
                        : pins.SetItem(2, pins[2] with { Direction = TrackDirection.Reverse }),
                }),
            };
            RouteModel route = await CreateRouteAsync(database).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, TestContext.CancellationToken).ConfigureAwait(false);
            if (!missingBacklink)
            {
                await SaveDivergingPathAsync(route, "wrong-end", 40).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => simulation.StartExploreAsync("wrong-end", 1, 1, TestContext.CancellationToken)).ConfigureAwait(false);
            }
            ExploreSession session = simulation.StartExplore(CreateExploreStart(), pilotRates);
            session.ApplyControls(new DrivingControls { Traction = 1 });
            ExploreState before = session.Observe();

            InvalidOperationException error = Assert.ThrowsExactly<InvalidOperationException>(() => session.Step(TimeSpan.FromSeconds(5)));

            Assert.Contains("reciprocal end", error.Message);
            Assert.AreEqual(before, session.Observe());
            Assert.HasCount(1, session.CaptureRecording().Operations);
        }

        [TestMethod]
        public async Task SimulationRouteRejectsUnavailableNativeTrackData()
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = new RouteModel(WorldLocation.None) { Id = Guid.NewGuid().ToString("N") };

            InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                SimulationRoute.StartAsync(route, TestContext.CancellationToken)).ConfigureAwait(false);

            Assert.Contains(route.Id, error.Message);
            Assert.IsNull(TrackWorld.Instance);
        }

        [TestMethod]
        public async Task SimulationRouteRejectsUnresolvedRailSection()
        {
            _ = GameService<TrackWorld>.Set(null, null);
            RouteModel route = await CreateRouteAsync(99).ConfigureAwait(false);

            InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                SimulationRoute.StartAsync(route, TestContext.CancellationToken)).ConfigureAwait(false);

            Assert.Contains(route.Id, error.Message);
            Assert.Contains("track section 99", error.Message);
            Assert.IsNull(TrackWorld.Instance);
        }

        [TestMethod]
        [DataRow(-1, "missing boundary pin 1")]
        [DataRow(0, "references missing rail node 0")]
        [DataRow(99, "references missing rail node 99")]
        public async Task SimulationRouteRejectsBrokenRailBoundaryBeforePublishing(int link, string reason)
        {
            _ = GameService<TrackWorld>.Set(null, null);
            TrackDatabase database = CreateJunctionDatabase();
            TrackNodeConnectorIndex stem = database.TrackNodeConnectors[1];
            ImmutableArray<TrackNodeConnector> pins = stem.TrackNodeConnectors;
            pins = link < 0 ? pins.RemoveAt(1) : pins.SetItem(1, pins[1] with { Link = link });
            database = database with { TrackNodeConnectors = database.TrackNodeConnectors.SetItem(1, stem with { TrackNodeConnectors = pins }) };
            RouteModel route = await CreateRouteAsync(database).ConfigureAwait(false);

            InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                SimulationRoute.StartAsync(route, TestContext.CancellationToken)).ConfigureAwait(false);

            Assert.Contains("FTS-RAIL-CONNECTOR", error.Message);
            Assert.Contains(route.Id, error.Message);
            Assert.Contains("rail node 1", error.Message);
            Assert.Contains(reason, error.Message);
            Assert.IsNull(TrackWorld.Instance);
        }

        [TestMethod]
        [DataRow(3, 0, 0)]
        [DataRow(1, 2, 2)]
        public async Task SimulationRouteRejectsInvalidJunctionSelectorBeforePublishing(int inbound, int mainRoute, int outbound)
        {
            _ = GameService<TrackWorld>.Set(null, null);
            const int index = 4;
            TrackDatabase database = CreateJunctionDatabase();
            JunctionNode junction = (JunctionNode)database.TrackNodes[index];
            database = database with
            {
                TrackNodes = database.TrackNodes.SetItem(index, junction with { MainRoute = mainRoute }),
                TrackNodeConnectors = database.TrackNodeConnectors.SetItem(index, database.TrackNodeConnectors[index] with { InboundCount = inbound }),
            };
            RouteModel route = await CreateRouteAsync(database).ConfigureAwait(false);
            InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                SimulationRoute.StartAsync(route, TestContext.CancellationToken)).ConfigureAwait(false);

            Assert.Contains("FTS-RAIL-CONNECTOR", error.Message);
            Assert.Contains($"rail node {index}: main route {mainRoute} is outside the {outbound} outbound pins", error.Message);
            Assert.IsNull(TrackWorld.Instance);
        }

        [TestMethod]
        public async Task SimulationRouteLogsRejectionAndPublicationInFreshProcess()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(RuntimeDataResolverTests), nameof(SimulationRouteLogsRejectionAndPublicationInFreshProcess), [], TestContext).ConfigureAwait(false))
                return;

            Assert.IsNull(TrackWorld.Instance);
            CancellationToken token = TestContext.CancellationToken;
            RouteModel broken = await CreateRouteAsync(99).ConfigureAwait(false);
            RouteModel valid = await CreateRouteAsync(CreateJunctionDatabase()).ConfigureAwait(false);
            string logPath;
            using (ApplicationSession session = ApplicationSession.Start())
            {
                logPath = session.LogPath;
                _ = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SimulationRoute.StartAsync(broken, token)).ConfigureAwait(false);
                Assert.IsNull(TrackWorld.Instance);
                _ = await SimulationRoute.StartAsync(valid, token).ConfigureAwait(false);
            }

            string log = await File.ReadAllTextAsync(logPath, token).ConfigureAwait(false);
            Assert.Contains($"Native simulation route {broken.Id} rejected", log);
            Assert.Contains("references missing native track section 99", log);
            Assert.Contains($"Published native simulation track world for route {valid.Id}", log);
            Assert.DoesNotContain($"Published native simulation track world for route {broken.Id}", log);
        }

        [TestMethod]
        public async Task PrepareAsyncKeepsLoadedNativeModelsAndRequestedSettings()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);

            RuntimeDataResolver prepared = await RuntimeDataResolver.PrepareAsync(route, false, null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual((route, await route.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false),
                await route.GetSignalConfigurationModel(CancellationToken.None).ConfigureAwait(false), false),
                (prepared.RouteData, prepared.TrackSections, prepared.SignalConfiguration, prepared.MetricUnits));
        }

        [TestMethod]
        public async Task PublishRegistersExactPreparedWorldAndResolver()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            RuntimeDataResolver prepared = await RuntimeDataResolver.PrepareAsync(route, false, null, CancellationToken.None).ConfigureAwait(false);

            prepared.Publish();

            Assert.AreEqual((prepared.TrackWorld, prepared), (TrackWorld.Instance, RuntimeDataResolver.Instance));
        }

        [TestMethod]
        public async Task InitializePublishesMatchingWorldAndRouteResolver()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);

            await RuntimeDataResolver.Initialize(route, false, null, CancellationToken.None).ConfigureAwait(false);

            Assert.AreEqual((route, RuntimeDataResolver.Instance.TrackWorld, false),
                (RuntimeDataResolver.Instance.RouteData, TrackWorld.Instance, RuntimeDataResolver.Instance.MetricUnits));
        }

        [TestMethod]
        public async Task PrepareAsyncWithCanceledTokenLeavesBothPublishedServicesUnchanged()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                await cancellation.CancelAsync().ConfigureAwait(false);

                _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    RuntimeDataResolver.PrepareAsync(route, true, null, cancellation.Token)).ConfigureAwait(false);
            }

            Assert.AreEqual((publishedResolver.TrackWorld, publishedResolver), (TrackWorld.Instance, RuntimeDataResolver.Instance));
        }

        [TestMethod]
        public async Task InitializeWithCanceledTokenLeavesBothPublishedServicesUnchanged()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                await cancellation.CancelAsync().ConfigureAwait(false);

                _ = await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    RuntimeDataResolver.Initialize(route, true, null, cancellation.Token)).ConfigureAwait(false);
            }

            Assert.AreEqual((publishedResolver.TrackWorld, publishedResolver), (TrackWorld.Instance, RuntimeDataResolver.Instance));
        }

        [TestMethod]
        [DataRow("TrackSections")]
        [DataRow("Track")]
        [DataRow("Signals")]
        public async Task PrepareAsyncCanceledWaitDoesNotPoisonSharedModelCache(string modelKind)
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            (Task sharedRead, Action completeRead, _) = await DelayNativeReadAsync(route, modelKind).ConfigureAwait(false);
            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                Task<RuntimeDataResolver> preparation = RuntimeDataResolver.PrepareAsync(route, true, null, cancellation.Token);
                await cancellation.CancelAsync().ConfigureAwait(false);

                try
                {
                    _ = await Assert.ThrowsAsync<OperationCanceledException>(() => preparation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken)).ConfigureAwait(false);
                }
                finally
                {
                    completeRead();
                }
                _ = await RuntimeDataResolver.PrepareAsync(route, true, null, CancellationToken.None).ConfigureAwait(false);

                Assert.AreSame(sharedRead, GetNativeRead(route, modelKind));
            }
        }

        [TestMethod]
        public async Task PrepareAsyncCanceledWaitLeavesBothPublishedServicesUnchanged()
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            (_, Action completeRead, _) = await DelayNativeReadAsync(route, "Track").ConfigureAwait(false);
            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                Task<RuntimeDataResolver> preparation = RuntimeDataResolver.PrepareAsync(route, true, null, cancellation.Token);
                await cancellation.CancelAsync().ConfigureAwait(false);

                try
                {
                    _ = await Assert.ThrowsAsync<OperationCanceledException>(() => preparation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken)).ConfigureAwait(false);

                    Assert.AreEqual((publishedResolver.TrackWorld, publishedResolver), (TrackWorld.Instance, RuntimeDataResolver.Instance));
                }
                finally
                {
                    completeRead();
                }
            }
        }

        [TestMethod]
        [DataRow("TrackSections")]
        [DataRow("Track")]
        [DataRow("Signals")]
        public async Task PrepareAsyncFaultLeavesBothPublishedServicesUnchanged(string modelKind)
        {
            RouteModel route = await CreateRouteAsync().ConfigureAwait(false);
            (_, _, Action<Exception> failRead) = await DelayNativeReadAsync(route, modelKind).ConfigureAwait(false);
            Task<RuntimeDataResolver> preparation = RuntimeDataResolver.PrepareAsync(route, true, null, CancellationToken.None);

            failRead(new InvalidOperationException("Native model read failed."));
            _ = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => preparation.WaitAsync(TimeSpan.FromSeconds(5), TestContext.CancellationToken)).ConfigureAwait(false);

            Assert.AreEqual((publishedResolver.TrackWorld, publishedResolver), (TrackWorld.Instance, RuntimeDataResolver.Instance));
        }

        [TestMethod]
        public async Task ExploreDrivesAuthoredNativeFormationAndReplaysAcrossProcesses()
        {
            Assert.IsTrue(await NativeTestIsolation.InvokeSequenceAsync(typeof(RuntimeDataResolverTests),
                [(nameof(RunAuthoredFormationAsync), ["provision"]), (nameof(RunAuthoredFormationAsync), ["drive"]),
                    (nameof(RunAuthoredFormationAsync), ["replay"]), (nameof(RunAuthoredFormationAsync), ["reordered"]),
                    (nameof(RunAuthoredFormationAsync), ["invalid-wagon"]), (nameof(RunAuthoredFormationAsync), ["heavier-wagon"])], TestContext).ConfigureAwait(false));
        }

        internal async Task RunAuthoredFormationAsync(string phase)
        {
            const string routeId = "formation-route";
            const string pathId = "diverging";
            const string formationId = "two-vehicles";
            const string engineId = "engine";
            const string wagonId = "wagon";
            CancellationToken token = TestContext.CancellationToken;
            FolderModel folder = new FolderModel("authored", Path.Combine(ModelStore.ContentRoot, "no-legacy-source"), new ContentModel());
            string recordingFile = Path.Combine(ModelStore.ContentRoot, "formation-recording.json");
            VehicleModel wagon = new VehicleModel { Id = wagonId, Mass = 20_000, TractiveForce = 0, ServiceBrakeForce = 10_000 };

            Assert.IsNull(TrackWorld.Instance);
            Assert.IsFalse(Directory.Exists(folder.ContentPath));
            if (phase == "provision")
            {
                RouteModel authored = await CreateRouteAsync(CreateJunctionDatabase(0), routeId, folder).ConfigureAwait(false);
                await SaveDivergingPathAsync(authored, pathId, 70).ConfigureAwait(false);
                await TestModelHandler<VehicleModelHeader>.SaveAsync(new VehicleModel
                {
                    Id = engineId, Mass = 40_000, TractiveForce = 60_000, ServiceBrakeForce = 50_000,
                    Category = TrainCarType.Engine, Propulsion = VehiclePropulsion.Diesel,
                }, folder).ConfigureAwait(false);
                await TestModelHandler<VehicleModelHeader>.SaveAsync(wagon, folder).ConfigureAwait(false);
                await TestModelHandler<FormationModelHeader>.SaveAsync(new FormationModel
                {
                    Id = formationId,
                    VehicleCount = 2,
                    PoweredVehicleCount = 1,
                    PropulsionKinds = VehiclePropulsion.Diesel,
                    Vehicles = [new FormationVehicle { VehicleId = engineId }, new FormationVehicle { VehicleId = wagonId, Reversed = true }],
                }, folder).ConfigureAwait(false);
                return;
            }

            RouteModel route = await folder.RouteModel(routeId, token).ConfigureAwait(false);
            Assert.IsNotNull(route);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, token).ConfigureAwait(false);
            if (phase == "drive")
            {
                InvalidDataException missing = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    simulation.StartExploreAsync(pathId, "missing", token)).ConfigureAwait(false);
                Assert.Contains("Native formation 'missing'", missing.Message);

                ExploreSession session = await simulation.StartExploreAsync(pathId, formationId, token).ConfigureAwait(false);
                Assert.AreSame(session.Formation, await folder.GetFormation(formationId, token).ConfigureAwait(false));
                Assert.AreEqual((engineId, false, wagonId, true), (session.Formation.Vehicles[0].VehicleId, session.Formation.Vehicles[0].Reversed,
                    session.Formation.Vehicles[1].VehicleId, session.Formation.Vehicles[1].Reversed));
                session.ApplyControls(new DrivingControls { Traction = 1 });
                session.Step(TimeSpan.FromSeconds(6));
                AssertFormationCheckpoint(session.Observe(), 6, 6, 92);

                session.ApplyControls(new DrivingControls { Brake = 1 });
                session.Step(TimeSpan.FromSeconds(7));
                AssertFormationCheckpoint(session.Observe(), 13, 0, 74);
                ExploreRecording recording = session.CaptureRecording();
                Assert.AreEqual(formationId, recording.FormationId);
                Assert.IsNull(recording.PilotRates);
                await File.WriteAllTextAsync(recordingFile, JsonSerializer.Serialize(recording), token).ConfigureAwait(false);
                return;
            }

            ExploreRecording capture = JsonSerializer.Deserialize<ExploreRecording>(await File.ReadAllTextAsync(recordingFile, token).ConfigureAwait(false));
            if (phase == "reordered")
            {
                InvalidDataException reordered = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => simulation.StartExploreReplayAsync(capture, token)).ConfigureAwait(false);
                Assert.Contains("different native formation or vehicle data", reordered.Message);

                FormationModel edited = await folder.GetFormation(formationId, token).ConfigureAwait(false);
                await TestModelHandler<FormationModelHeader>.SaveAsync(edited with { Vehicles = [edited.Vehicles[1], edited.Vehicles[0]] }, folder).ConfigureAwait(false);
                await TestModelHandler<VehicleModelHeader>.SaveAsync(wagon with { Mass = 0 }, folder).ConfigureAwait(false);
                return;
            }

            if (phase == "invalid-wagon")
            {
                InvalidDataException invalidVehicle = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    simulation.StartExploreAsync(pathId, formationId, token)).ConfigureAwait(false);
                Assert.Contains("invalid mass or force data for vehicle 'wagon'", invalidVehicle.Message);
                await TestModelHandler<VehicleModelHeader>.SaveAsync(wagon with { Mass = 80_000 }, folder).ConfigureAwait(false);
                return;
            }

            if (phase == "heavier-wagon")
            {
                InvalidDataException changed = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => simulation.StartExploreReplayAsync(capture, token)).ConfigureAwait(false);
                Assert.Contains("different native formation or vehicle data", changed.Message);
                ExploreSession heavier = await simulation.StartExploreAsync(pathId, formationId, token).ConfigureAwait(false);
                heavier.ApplyControls(new DrivingControls { Traction = 1 });
                heavier.Step(TimeSpan.FromSeconds(6));
                ExploreState state = heavier.Observe();
                Assert.AreEqual(1, state.NodeIndex);
                Assert.AreEqual(3.0, state.Speed, 0.00001);
                Assert.AreEqual(99.0, state.SectionOffset, 0.00001);
                return;
            }

            Assert.AreEqual("replay", phase);
            ExploreSession replay = await simulation.StartExploreReplayAsync(capture, token).ConfigureAwait(false);
            foreach (ExploreOperation operation in capture.Operations)
                replay.Replay(operation);
            AssertFormationCheckpoint(replay.Observe(), 13, 0, 74);
            CollectionAssert.AreEqual(capture.Operations.ToArray(), replay.CaptureRecording().Operations.ToArray());

            // Leave the order edit for the next process to observe with an empty cache.
            FormationModel original = replay.Formation;
            await TestModelHandler<FormationModelHeader>.SaveAsync(original with { Vehicles = [original.Vehicles[1], original.Vehicles[0]] }, folder).ConfigureAwait(false);
        }

        [TestMethod]
        public async Task ExploreDrivesImportedFormationWithoutLegacySource()
        {
            Assert.IsTrue(await NativeTestIsolation.InvokeSequenceAsync(typeof(RuntimeDataResolverTests),
                [(nameof(RunImportedFormationAsync), [true]), (nameof(RunImportedFormationAsync), [false])], TestContext).ConfigureAwait(false));
        }

        internal async Task RunImportedFormationAsync(bool importing)
        {
            const string routeId = "imported-formation-route";
            const string pathId = "diverging";
            const string consistId = "imported";
            CancellationToken token = TestContext.CancellationToken;
            string source = Path.Combine(ModelStore.ContentRoot, "legacy-formation-fixture");
            FolderModel folder = new FolderModel("imported-formation", source, new ContentModel());
            string selectionFile = Path.Combine(ModelStore.ContentRoot, "imported-formation-id.txt");
            if (importing)
            {
                const string signature = "SIMISA@@@@@@@@@@JINX0D0t______\n\n";
                string consists = Directory.CreateDirectory(Path.Combine(source, "TRAINS", "CONSISTS")).FullName;
                string trainset = Directory.CreateDirectory(Path.Combine(source, "TRAINS", "TRAINSET", "Stock")).FullName;
                await File.WriteAllTextAsync(Path.Combine(consists, consistId + ".con"), signature + """
                    Train ( TrainCfg ( Imported
                        Name ( Comment ( "editor label" ) Include )
                        Engine ( UiD ( 9 ) EngineData ( Motor Stock ) )
                        Wagon ( UiD ( 0 ) Flip ( ) WagonData ( Trailer Stock ) )
                    ) )
                    """, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(trainset, "Motor.eng"), signature + """
                    Wagon ( Motor Type ( Passenger ) Mass ( 40t ) MaxBrakeForce ( 100kN ) )
                    Engine ( Motor Type ( Diesel ) MaxForce ( 60kN ) )
                    """, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(trainset, "Trailer.wag"), "\t" + signature + """
                    Wagon ( Trailer Type ( Freight ) Comment "editor note" Mass ( 20t )
                        UnknownBlock ( ")" "(" Comment ( Include ( ignored.inc ) ) )
                        #marker "("
                        MaxBrakeForce ( 100kN )
                        Comment "trailing note"
                    )
                    """, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(trainset, "SubMotor.eng"), signature +
                    "Wagon ( SubMotor Mass ( 20q ) ) Engine ( SubMotor ORTSOptional ( 1 ) )", token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(trainset, "Control.eng"), signature +
                    "Wagon ( Control Type ( Carriage ) Mass ( 20t ) ) Engine ( Control Type ( Control ) )", token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(trainset, "Untyped.eng"), signature +
                    "Wagon ( Untyped Type Mass ( 30t ) ) Engine ( Untyped Type MaxForce ( 24kN ) )", token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(trainset, "Light.wag"), signature +
                    "Wagon ( Light FreightAnim ( freight.s 1 1 ) )", token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(consists, "partial.con"), signature + """
                    Train ( TrainCfg ( Partial
                        Engine ( EngineData ( SubMotor Stock ) )
                        Wagon ( UiD ( 1 ) Flip ( ) WagonData ( Light Stock ) )
                        Wagon ( UiD ( 1 ) WagonData ( Light Stock ) )
                        Wagon ( UiD ( 0 ) WagonData ( Light Stock ) )
                        Engine ( UiD ( 2 ) EngineData ( Control Stock ) )
                    ) )
                    """, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(consists, "untyped.con"), signature +
                    "Train ( TrainCfg ( Untyped Engine ( UiD ( 0 ) EngineData ( Untyped Stock ) ) ) )", token).ConfigureAwait(false);
                FormationModel untyped = await ContentModelConverter.ConvertFormation(folder, "untyped", token).ConfigureAwait(false);
                VehicleModel untypedMotor = await folder.GetVehicle(untyped.Vehicles[0].VehicleId, token).ConfigureAwait(false);
                Assert.AreEqual((30_000d, (double?)24_000d, VehiclePropulsion.Unknown), (untypedMotor.Mass, untypedMotor.TractiveForce, untypedMotor.Propulsion));
                FormationModel partial = await ContentModelConverter.ConvertFormation(folder, "partial", token).ConfigureAwait(false);
                CollectionAssert.AreEqual(new string[] { null, null, null, "0", "2" }, partial.Vehicles.Select(entry => entry.MemberId).ToArray());
                Assert.IsTrue(partial.Vehicles[1].Reversed);
                VehicleModel incompleteEngine = await folder.GetVehicle(partial.Vehicles[0].VehicleId, token).ConfigureAwait(false);
                Assert.AreEqual(10_000d, incompleteEngine.Mass);
                Assert.IsNull(incompleteEngine.TractiveForce);
                Assert.AreEqual(10_000d, (await folder.GetVehicle(partial.Vehicles[1].VehicleId, token).ConfigureAwait(false)).Mass);

                await RejectSourceEditAsync(Path.Combine(consists, consistId + ".con"), "Train (", "Unexpected (", "Expected 'train' block").ConfigureAwait(false);
                await RejectSourceEditAsync(Path.Combine(consists, consistId + ".con"), "Motor Stock", "\"Sub\\Motor\" Stock", "vehicle basename").ConfigureAwait(false);
                await RejectSourceEditAsync(Path.Combine(consists, consistId + ".con"), "Train (", "Include ( missing.inc )\nTrain (", "Include").ConfigureAwait(false);
                await RejectSourceEditAsync(Path.Combine(trainset, "Trailer.wag"), "Mass ( 20t )", "UnknownBlock ( Include ( missing.inc ) ) Mass ( 20t )", "Include").ConfigureAwait(false);

                FormationModel first = await ContentModelConverter.ConvertFormation(folder, consistId, token).ConfigureAwait(false);
                string motorId = first.Vehicles[0].VehicleId;
                Assert.AreEqual(consistId, first.Id);
                Assert.AreEqual("Stock-Motor.eng", motorId);
                Assert.AreEqual(0d, (await folder.GetVehicle(motorId, token).ConfigureAwait(false)).ServiceBrakeForce);

                FormationModel formation = await ContentModelConverter.ConvertFormation(folder, consistId.ToUpperInvariant(), token).ConfigureAwait(false);
                Assert.AreEqual("Include", formation.Name);
                Assert.AreEqual(first.Id, formation.Id, true);
                Assert.AreEqual(motorId, formation.Vehicles[0].VehicleId);
                Assert.AreSame(formation, await folder.GetFormation(formation.Id, token).ConfigureAwait(false));

                string stockA = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(trainset), "Stock-A")).FullName;
                File.Copy(Path.Combine(trainset, "Trailer.wag"), Path.Combine(stockA, "Coach%2D.wag"));
                File.Copy(Path.Combine(trainset, "Trailer.wag"), Path.Combine(trainset, "A-Coach%2D.wag"));
                string originalConsist = await File.ReadAllTextAsync(Path.Combine(consists, consistId + ".con"), token).ConfigureAwait(false);
                await File.WriteAllTextAsync(Path.Combine(consists, "other.con"), originalConsist.Replace(
                    "Wagon ( UiD ( 0 ) Flip ( ) WagonData ( Trailer Stock ) )", """
                    Wagon ( UiD ( 0 ) Flip ( ) WagonData ( TRAILER stock ) )
                    Wagon ( UiD ( 1 ) WagonData ( Coach%2D Stock-A ) )
                    Wagon ( UiD ( 2 ) WagonData ( A-Coach%2D Stock ) )
                    """, StringComparison.Ordinal), token).ConfigureAwait(false);
                FormationModel other = await ContentModelConverter.ConvertFormation(folder, "other", token).ConfigureAwait(false);
                Assert.AreNotEqual(formation.Id, other.Id);
                Assert.AreEqual(formation.Vehicles[0].VehicleId, other.Vehicles[0].VehicleId, true);
                Assert.AreEqual(formation.Vehicles[1].VehicleId, other.Vehicles[1].VehicleId, true);
                Assert.AreEqual("Stock%2DA-Coach%252D.wag", other.Vehicles[2].VehicleId);
                Assert.AreEqual("Stock-A%2DCoach%252D.wag", other.Vehicles[3].VehicleId);
                await ImportedNativeExploreTests.SupplyFixtureBrakesAsync(formation, ImmutableDictionary<string, double>.Empty
                    .Add("Stock-Motor.eng", 50_000).Add("Stock-Trailer.wag", 10_000), token).ConfigureAwait(false);
                RouteModel authored = await CreateRouteAsync(CreateJunctionDatabase(0), routeId, folder).ConfigureAwait(false);
                await SaveDivergingPathAsync(authored, pathId, 70).ConfigureAwait(false);
                await File.WriteAllLinesAsync(selectionFile, [formation.Id, other.Id], token).ConfigureAwait(false);
                Directory.Delete(source, recursive: true);
                return;

                async Task RejectSourceEditAsync(string path, string originalText, string replacement, string diagnostic)
                {
                    string original = await File.ReadAllTextAsync(path, token).ConfigureAwait(false);
                    Assert.Contains(originalText, original);
                    await File.WriteAllTextAsync(path, original.Replace(originalText, replacement, StringComparison.Ordinal), token).ConfigureAwait(false);
                    try
                    {
                        InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                            ContentModelConverter.ConvertFormation(folder, consistId, token)).ConfigureAwait(false);
                        Assert.Contains(diagnostic.ToUpperInvariant(), error.Message.ToUpperInvariant());
                    }
                    finally
                    {
                        await File.WriteAllTextAsync(path, original, token).ConfigureAwait(false);
                    }
                }
            }

            Assert.IsFalse(Directory.Exists(source));
            string[] formationIds = await File.ReadAllLinesAsync(selectionFile, token).ConfigureAwait(false);
            ImmutableArray<FormationModelHeader> formations = await folder.GetFormations(token).ConfigureAwait(false);
            Assert.HasCount(4, formations);
            FormationModelHeader imported = formations.Single(header => string.Equals(header.Id, formationIds[0], StringComparison.OrdinalIgnoreCase));
            FormationModelHeader partialHeader = formations.Single(header => header.Id == "partial");
            Assert.IsNotInstanceOfType<FormationModel>(imported);
            Assert.AreEqual((2, 1, 1, VehiclePropulsion.Diesel), (imported.VehicleCount, imported.PoweredVehicleCount, imported.UnpoweredVehicleCount, imported.PropulsionKinds));
            Assert.AreEqual((5, 1, 4, VehiclePropulsion.Unknown), (partialHeader.VehicleCount, partialHeader.PoweredVehicleCount, partialHeader.UnpoweredVehicleCount, partialHeader.PropulsionKinds));

            ImmutableArray<VehicleModelHeader> vehicles = await folder.GetVehicles(token).ConfigureAwait(false);
            VehicleModelHeader motorHeader = vehicles.Single(header => string.Equals(header.Id, "Stock-Motor.eng", StringComparison.OrdinalIgnoreCase));
            VehicleModelHeader trailerHeader = vehicles.Single(header => string.Equals(header.Id, "Stock-Trailer.wag", StringComparison.OrdinalIgnoreCase));
            Assert.IsNotInstanceOfType<VehicleModel>(motorHeader);
            Assert.AreEqual((TrainCarType.Engine, VehiclePropulsion.Diesel), (motorHeader.Category, motorHeader.Propulsion));
            Assert.AreEqual(VehicleLoadCapabilities.Passenger, motorHeader.LoadCapabilities);
            Assert.AreEqual((TrainCarType.Wagon, VehiclePropulsion.None), (trailerHeader.Category, trailerHeader.Propulsion));
            Assert.AreEqual(VehicleLoadCapabilities.Freight, trailerHeader.LoadCapabilities);
            VehicleModelHeader controlHeader = vehicles.Single(header => header.Id == "Stock-Control.eng");
            Assert.AreEqual((TrainCarType.Wagon, VehiclePropulsion.None), (controlHeader.Category, controlHeader.Propulsion));
            Assert.AreEqual(VehicleLoadCapabilities.Passenger, controlHeader.LoadCapabilities);
            VehicleModelHeader lightHeader = vehicles.Single(header => header.Id == "Stock-Light.wag");
            Assert.AreEqual((TrainCarType.Wagon, VehiclePropulsion.None), (lightHeader.Category, lightHeader.Propulsion));
            Assert.AreEqual(VehicleLoadCapabilities.None, lightHeader.LoadCapabilities);

            RouteModel route = await folder.RouteModel(routeId, token).ConfigureAwait(false);
            SimulationRoute simulation = await SimulationRoute.StartAsync(route, token).ConfigureAwait(false);
            InvalidDataException unknown = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                simulation.StartExploreAsync(pathId, "partial", token)).ConfigureAwait(false);
            Assert.Contains("known tractive force", unknown.Message);
            InvalidDataException incomplete = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                simulation.StartExploreAsync(pathId, formationIds[1], token)).ConfigureAwait(false);
            Assert.Contains("invalid mass or force data", incomplete.Message);
            ExploreSession session = await simulation.StartExploreAsync(pathId, formationIds[0], token).ConfigureAwait(false);
            Assert.HasCount(2, session.Formation.Vehicles);
            FormationVehicle motor = session.Formation.Vehicles[0];
            FormationVehicle trailer = session.Formation.Vehicles[1];
            Assert.AreEqual("9", motor.MemberId);
            Assert.AreEqual("0", trailer.MemberId);
            Assert.IsFalse(motor.Reversed);
            Assert.IsTrue(trailer.Reversed);
            VehicleModel motorDefinition = await folder.GetVehicle(motor.VehicleId, token).ConfigureAwait(false);
            VehicleModel trailerDefinition = await folder.GetVehicle(trailer.VehicleId, token).ConfigureAwait(false);
            Assert.AreEqual((40_000d, (double?)60_000d, 50_000d), (motorDefinition.Mass, motorDefinition.TractiveForce, motorDefinition.ServiceBrakeForce));
            Assert.AreEqual((20_000d, (double?)0d, 10_000d), (trailerDefinition.Mass, trailerDefinition.TractiveForce, trailerDefinition.ServiceBrakeForce));

            session.ApplyControls(new DrivingControls { Traction = 1 });
            session.Step(TimeSpan.FromSeconds(6));
            AssertFormationCheckpoint(session.Observe(), 6, 6, 92);
            session.ApplyControls(new DrivingControls { Brake = 1 });
            session.Step(TimeSpan.FromSeconds(7));
            AssertFormationCheckpoint(session.Observe(), 13, 0, 74);
        }

        private static void AssertFormationCheckpoint(ExploreState state, int seconds, double speed, double offset)
        {
            Assert.AreEqual((TimeSpan.FromSeconds(seconds), 3, 0, TrackDirection.Reverse), (state.Clock, state.NodeIndex, state.SectionIndex, state.Direction));
            Assert.AreEqual(speed, state.Speed, 0.00001);
            Assert.AreEqual(offset, state.SectionOffset, 0.00001);
            Assert.IsFalse(state.AtTrackLimit);
        }

        private static Task<RouteModel> CreateRouteAsync() => CreateRouteAsync(1);

        private static Task<RouteModel> CreateRouteAsync(int railSectionIndex) => CreateRouteAsync(CreateDatabase(0, railSectionIndex));

        private static Task<RouteModel> CreateRouteAsync(TrackDatabase railDatabase) => CreateRouteAsync(railDatabase, Guid.NewGuid().ToString("N"));

        private static Task<RouteModel> CreateRouteAsync(TrackDatabase railDatabase, string routeId) => CreateRouteAsync(railDatabase, routeId, null);

        private static async Task<RouteModel> CreateRouteAsync(TrackDatabase railDatabase, string routeId, FolderModel folder)
        {
            RouteModel route = new RouteModel(WorldLocation.None) { Id = routeId };
            if (folder != null)
                await TestModelHandler<RouteModelHeader>.SaveAsync(route, folder).ConfigureAwait(false);
            TrackSectionModel sections = new TrackSectionModel
            {
                Id = route.Id,
                TrackSections = ImmutableDictionary<int, TrackSection>.Empty.Add(1,
                    new TrackSection { SectionIndex = 1, Gauge = 1.435f, Length = 100 }),
            };
            TrackModel track = new TrackModel
            {
                Id = route.Id,
                TrackDatabase = railDatabase,
                RoadDatabase = CreateDatabase(200, 1),
            };

            // TestEnvironment redirects this native persistence to the assembly's isolated content root.
            await TestModelHandler<TrackSectionModel>.SaveAsync(sections, route).ConfigureAwait(false);
            await TestModelHandler<TrackModel>.SaveAsync(track, route).ConfigureAwait(false);
            await TestModelHandler<SignalConfigurationModel>.SaveAsync(new SignalConfigurationModel { Id = route.Id }, route).ConfigureAwait(false);
            return route;
        }

        private static WorldLocation At(float x, float z) => new WorldLocation(1, 1, x, 0, z);

        private static TrackDatabase CreateJunctionDatabase() => CreateJunctionDatabase(0);

        private static TrackDatabase CreateJunctionDatabase(int mainRoute)
        {
            WorldLocation stemEnd = At(0, 0);
            Tile tile = stemEnd.Tile;
            WorldLocation junction = At(0, 100);
            WorldLocation mainEnd = At(0, 200);
            WorldLocation branchEnd = At(100, 100);
            return new TrackDatabase
            {
                TrackNodes = ImmutableArray.Create<TrackNodeBase>(null,
                    Vector(1, stemEnd, junction, 0), Vector(2, junction, mainEnd, 0),
                    Vector(3, branchEnd, junction, -MathHelper.PiOver2),
                    new JunctionNode(junction, tile, Vector3.Zero) { NodeIndex = 4, MainRoute = mainRoute },
                    new EndNode(stemEnd, tile, Vector3.Zero) { NodeIndex = 5 },
                    new EndNode(mainEnd, tile, Vector3.Zero) { NodeIndex = 6 },
                    new EndNode(branchEnd, tile, Vector3.Zero) { NodeIndex = 7 }),
                TrackNodeConnectors = ImmutableArray.Create(new TrackNodeConnectorIndex(),
                    Pins(1, 1, Pin(5, TrackDirection.Ahead), Pin(4, TrackDirection.Ahead)),
                    Pins(2, 1, Pin(4, TrackDirection.Reverse), Pin(6, TrackDirection.Ahead)),
                    Pins(3, 1, Pin(7, TrackDirection.Ahead), Pin(4, TrackDirection.Ahead)),
                    Pins(4, 1, Pin(1, TrackDirection.Ahead), Pin(2, TrackDirection.Reverse), Pin(3, TrackDirection.Ahead)),
                    Pins(5, 1, Pin(1, TrackDirection.Reverse)), Pins(6, 1, Pin(2, TrackDirection.Ahead)),
                    Pins(7, 1, Pin(3, TrackDirection.Reverse))),
            };

            VectorNode Vector(int index, WorldLocation start, WorldLocation end, float yaw) => new VectorNode(start, tile, end)
            {
                NodeIndex = index,
                VectorSections = ImmutableArray.Create(new VectorSectionNode(start, tile, new Vector3(0, yaw, 0), end) { NodeIndex = 1 }),
            };

            static TrackNodeConnector Pin(int link, TrackDirection direction) => new TrackNodeConnector { Link = link, Direction = direction };

            static TrackNodeConnectorIndex Pins(int index, int inbound, params TrackNodeConnector[] connectors) => new TrackNodeConnectorIndex
            {
                NodeIndex = index,
                InboundCount = inbound,
                TrackNodeConnectors = connectors.Select((pin, index) => pin with
                {
                    ConnectorType = index < inbound ? ConnectorType.InPin : ConnectorType.OutPin,
                }).ToImmutableArray(),
            };
        }

        private static TrackDatabase CreateDatabase(float x, int sectionIndex)
        {
            WorldLocation start = new WorldLocation(new Tile(0, 0), new Vector3(x, 0, 0));
            WorldLocation end = new WorldLocation(new Tile(0, 0), new Vector3(x, 0, 100));
            VectorSectionNode section = new VectorSectionNode(start, new Tile(0, 0), Vector3.Zero, end) { NodeIndex = sectionIndex };
            VectorNode node = new VectorNode(start, new Tile(0, 0), end)
            {
                NodeIndex = 1,
                VectorSections = ImmutableArray.Create(section),
            };
            return new TrackDatabase
            {
                TrackNodes = ImmutableArray.Create<TrackNodeBase>(null, node),
                TrackNodeConnectors = ImmutableArray.Create(new TrackNodeConnectorIndex(), new TrackNodeConnectorIndex()),
            };
        }

        private static async Task<(Task Read, Action Complete, Action<Exception> Fail)> DelayNativeReadAsync(RouteModel route, string modelKind)
        {
            TrackSectionModel sections = await route.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false);
            TrackModel track = await route.GetTrackModel(CancellationToken.None).ConfigureAwait(false);
            SignalConfigurationModel signals = await route.GetSignalConfigurationModel(CancellationToken.None).ConfigureAwait(false);

            // Earlier reads must already be complete so PrepareAsync reaches the pending task before the test cancels or faults it.
            return modelKind switch
            {
                "TrackSections" => DelayRead(route, sections),
                "Track" => DelayRead(route, track),
                "Signals" => DelayRead(route, signals),
                _ => throw new ArgumentOutOfRangeException(nameof(modelKind)),
            };
        }

        private static (Task Read, Action Complete, Action<Exception> Fail) DelayRead<TModel>(RouteModel route, TModel model) where TModel : ModelBase
        {
            TaskCompletionSource<TModel> completion = new TaskCompletionSource<TModel>(TaskCreationOptions.RunContinuationsAsynchronously);
            TestModelHandler<TModel>.SetLoadTask(route.Hierarchy(route.Id), completion.Task);
            return (completion.Task, () => completion.SetResult(model), completion.SetException);
        }

        private static Task GetNativeRead(RouteModel route, string modelKind)
        {
            return modelKind switch
            {
                "TrackSections" => route.GetTrackSectionModel(CancellationToken.None),
                "Track" => route.GetTrackModel(CancellationToken.None),
                "Signals" => route.GetSignalConfigurationModel(CancellationToken.None),
                _ => throw new ArgumentOutOfRangeException(nameof(modelKind)),
            };
        }

        private abstract class TestModelHandler<TModel> : ContentHandlerBase<TModel> where TModel : ModelBase
        {
            public static Task SaveAsync<TActual>(TActual model, ModelBase parent) where TActual : TModel => Create(model, parent, CancellationToken.None);

            public static void SetLoadTask(string key, Task<TModel> loadTask) => modelTaskCache[key] = loadTask;
        }

        public TestContext TestContext { get; set; }
    }
}