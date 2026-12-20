using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Track;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.Simulation.Physics;
using Orts.Simulation.Timetables;
using Orts.Simulation.Track;
using Orts.Simulation.World;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private static readonly int[] expectedArray2917 = new[] { 29, 17 };


        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task TimetableTurntableResumeContinuesSavedPhaseAsync(bool aboard)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(TimetableTurntableResumeContinuesSavedPhaseAsync), [aboard], TestContext).ConfigureAwait(false))
                return;

            const string poolName = "bridge";
            const float stepAngle = MathHelper.Pi / 6;
            Matrix bridgeOrigin = Matrix.CreateTranslation(-57, 0, 4);
            CancellationToken token = TestContext.CancellationToken;
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            fixture.Sections = fixture.Sections with
            {
                TrackShapePaths = ImmutableDictionary<int, ImmutableArray<TrackShapePath>>.Empty.Add(4,
                    [new TrackShapePath { TrackSections = [1] }, new TrackShapePath { TrackSections = [1], ShapeOffset = new TrackShapeOffset(Vector3.Zero, 90) }]),
            };
            Simulation source = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            Directory.CreateDirectory(source.RouteFolder.OpenRailsRouteFolder);
            await File.WriteAllTextAsync(Path.Combine(source.RouteFolder.OpenRailsRouteFolder, "turntables.dat"), """
                SIMISA@@@@@@@@@@JINX0D0t______
                2
                turntable ( wfile ( w+000002+000001.w ) uid ( 41 ) diameter ( 30 ) )
                turntable ( wfile ( w+000001+000001.w ) uid ( 42 ) diameter ( 30 ) trackshapeindex ( 4 ) )
                """, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            source.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            source.Start(token);
            SimulatorSaveState seed = await source.Snapshot().ConfigureAwait(false);
            TrainSaveState player = seed.Trains[0];
            TTTrain template = new TTTrain();
            typeof(Orts.Simulation.Physics.Train).GetProperty(nameof(template.RearTrackTraveller)).SetValue(template, source.PlayerLocomotive.Train.RearTrackTraveller);
            TrainSaveState timetable = await template.Snapshot().ConfigureAwait(false);
            MovingTableState phase = aboard ? MovingTableState.AccessOnMovingTable : MovingTableState.AccessToMovingTable;
            TimetablePoolSaveState pool = new TimetablePoolSaveState
            {
                PoolType = TimetablePoolType.TimetableTurntablePool,
                PoolName = poolName,
                TurntableIndex = 1,
                AccessDetails = [new AccessPathDetailSaveState { AccessPath = player.ValidRoutes[0], AccessTraveller = player.TravellerSaveState, TableExitIndex = 0 }],
                PoolDetails = [new TimetablePoolDetailSaveState
                {
                    StoragePath = player.ValidRoutes[0], StoragePathTraveller = player.TravellerSaveState,
                    StoragePathReverseTraveller = player.TravellerSaveState,
                    AccessPaths = [], StoredUnits = [], ClaimedUnits = [], TableExitIndex = 1,
                }],
            };
            seed = seed with
            {
                TimetableFile = "synthetic.timetable-or",
                Trains = [player with
                {
                    TrainType = TrainType.Player,
                    LeadLocomotive = 0,
                    TrainControlMode = aboard ? TrainControlMode.TurnTable : TrainControlMode.AutoNode,
                    AiTrainSaveState = timetable.AiTrainSaveState with { MovementState = AiMovementState.Static },
                    TimetableTrainSaveState = timetable.TimetableTrainSaveState with
                    {
                        CreatePoolDirection = PoolExitDirection.Backward,
                        PoolExitDirection = PoolExitDirection.Forward,
                        TrainOnTurntableSaveState = new TimetableTurntableControlSaveState
                        {
                            ParentIndex = 1, PoolName = poolName, MovingTableState = phase, MovingTableAction = MovingTableAction.FromAccess,
                            TrainNumber = aboard ? null : player.TrainNumber, FrontOnBoard = !aboard, TurnTableExit = 1,
                            TrainSpeedMax = 18, TrainSpeedSignal = 17, TrainSpeedLimit = 16,
                            TableRelativeCarPositions = aboard ? [source.PlayerLocomotive.WorldPosition.XNAMatrix * Matrix.Invert(bridgeOrigin)] : default,
                        },
                    },
                }],
                ActiveMovingTable = 0, // The player's viewer selected a different table.
                MovingTables = [new MovingTableSaveState { Index = 41 }, new MovingTableSaveState
                {
                    Index = 42, Used = true, ConnectedTrackEnd = 0, SendNotifications = false, TurntableFrameRate = 30,
                    WaitingTrains = [29, 17], TrainsOnTable = aboard ? [new TrainOnTableItem(player.TrainNumber, true, true)] : [],
                    ForwardConnection = new ConnectionItem(true, true, 1), BackwardConnection = new ConnectionItem(false, false, -1),
                }],
                TimeTablePools = SaveStateMap<string, TimetablePoolSaveState>.Capture(new Dictionary<string, TimetablePoolSaveState> { [poolName] = pool }),
            };

            Simulation live = await RestoreTimetableAsync(source, seed, token).ConfigureAwait(false);
            TTTrain liveTrain = Assert.IsInstanceOfType<TTTrain>(live.Trains[0]);
            TurnTable liveTable = Assert.IsInstanceOfType<TurnTable>(live.MovingTables[1]);
            Matrix entryCar = liveTrain.Cars[0].WorldPosition.XNAMatrix;
            if (aboard)
            {
                liveTable.ComputeCenter(new WorldPosition(liveTable.WorldPosition.Tile, bridgeOrigin));
                liveTable.ReInitTrainPositions(bridgeOrigin);
                liveTable.ComputeTrainPosition(liveTrain);
                liveTable.AutoRotationDirection = Rotation.Clockwise;
                liveTrain.ActiveTurntable.UpdateTurntableStatePlayer(10);
                liveTable.PerformUpdateActions(Matrix.CreateRotationY(liveTable.YAngle) * bridgeOrigin);
                Assert.AreEqual(-stepAngle, liveTable.YAngle, 0.00001f);
            }

            string saveFile = Path.Combine(fixture.ContentRoot, "bridge" + FileNameExtensions.SaveFile);
            await GameSaveFile.PublishNewAsync(saveFile, new GameSaveState
            {
                Metadata = new GameSaveHeader { Route = source.RouteModel.Id, Path = source.PathName, InitialLocation = source.InitialLocation },
                Payload = new GameSavePayload { Simulator = await live.Snapshot().ConfigureAwait(false) },
            }, token).ConfigureAwait(false);
            GameSaveState save = await GameSaveFile.ReadAsync(saveFile, token).ConfigureAwait(false);
            Simulation resumed = await RestoreTimetableAsync(source, save.Payload.Simulator, token).ConfigureAwait(false);
            TTTrain train = Assert.IsInstanceOfType<TTTrain>(resumed.Trains[0]);
            TurnTable table = Assert.IsInstanceOfType<TurnTable>(resumed.MovingTables[1]);
            TimetableTurntableControl control = train.ActiveTurntable;
            Assert.AreEqual(PoolExitDirection.Backward, train.CreatePoolDirection);
            Assert.AreEqual(PoolExitDirection.Forward, train.PoolExitDirection);
            Assert.AreEqual(phase, control.MovingTableState);
            Assert.AreEqual(MovingTableAction.FromAccess, control.MovingTableAction);
            Assert.AreSame(resumed.MovingTables[0], resumed.ActiveMovingTable);
            Assert.AreSequenceEqual(expectedArray2917, table.WaitingTrains);
            TimetableTurntablePool restoredPool = Assert.IsInstanceOfType<TimetableTurntablePool>(resumed.PoolHolder.Pools[poolName]);
            TrackCircuitSection section = restoredPool.AdditionalTurntableDetails.AccessPaths[0].AccessPath[0].TrackCircuitSection;
            Assert.AreSame(TrackCircuitSection.TrackCircuitList[section.Index], section);

            if (aboard)
            {
                Assert.HasCount(1, table.TrainsOnMovingTable);
                TrainOnMovingTable occupant = table.TrainsOnMovingTable[0];
                Assert.AreSame(train, occupant.Train);
                Assert.IsTrue(occupant.FrontOnBoard && occupant.BackOnBoard);
                occupant.SetBackState(false);
                Assert.IsFalse((await control.Snapshot().ConfigureAwait(false)).RearOnBoard, "Controller and table must share the physical record.");
                occupant.SetBackState(true);
                Assert.AreEqual(1, table.ForwardConnectedTarget);
                Assert.AreEqual(Rotation.Clockwise, table.AutoRotationDirection);
                Assert.AreEqual(-stepAngle, table.TargetY, 0.00001f);

                table.ComputeCenter(new WorldPosition(table.WorldPosition.Tile, bridgeOrigin));
                table.ReInitTrainPositions(Matrix.CreateRotationY(table.YAngle) * bridgeOrigin);
                AssertCarPoseAt(-stepAngle);
                control.UpdateTurntableStatePlayer(10);
                table.PerformUpdateActions(Matrix.CreateRotationY(table.YAngle) * bridgeOrigin);
                Assert.AreEqual(-2 * stepAngle, table.YAngle, 0.00001f);
                AssertCarPoseAt(-2 * stepAngle);
                control.UpdateTurntableStatePlayer(10);
                Assert.IsTrue(table.ForwardConnected); // The controller's actual Update connected the bridge at the saved target.
                Assert.AreEqual(1, table.ConnectedTrackEnd);

                SimulatorSaveState missingPoses = save.Payload.Simulator with
                {
                    Trains = [save.Payload.Simulator.Trains[0] with
                    {
                        TimetableTrainSaveState = save.Payload.Simulator.Trains[0].TimetableTrainSaveState with
                        {
                            TrainOnTurntableSaveState = save.Payload.Simulator.Trains[0].TimetableTrainSaveState.TrainOnTurntableSaveState with
                            {
                                TableRelativeCarPositions = default,
                            },
                        },
                    }],
                };

                // Queue the same distance action as departure, without requiring another authored subpath.
                Type actionType = typeof(Train).Assembly.GetType("Orts.Simulation.Physics.ClearMovingTableAction", throwOnError: true);
                object action = Activator.CreateInstance(actionType, [0f, 18f]);
                object actions = typeof(Train).GetProperty("RequiredActions", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);
                _ = actions.GetType().GetMethod("InsertAction").Invoke(actions, [action]);
                SimulatorSaveState departure = await resumed.Snapshot().ConfigureAwait(false);
                Assert.IsTrue(departure.Trains[0].DistanceTravelledActions.Any(item => item.ActionItemType == ActionItemType.ClearMovingTable && item.OriginalMaxTrainSpeed == 18));
                Simulation departing = await RestoreTimetableAsync(source, departure, token).ConfigureAwait(false);
                TTTrain departingTrain = Assert.IsInstanceOfType<TTTrain>(departing.Trains[0]);
                _ = typeof(Train).GetMethod("ObtainRequiredActions", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(departingTrain, [0]);
                Assert.IsNull(departingTrain.ActiveTurntable);
                Assert.IsFalse(departing.MovingTables[1].InUse);

                InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RestoreTimetableAsync(source, missingPoses, token)).ConfigureAwait(false);
                Assert.Contains("bridge-relative car positions", error.Message, System.StringComparison.Ordinal);
                return;
            }
            else
            {
                Assert.IsEmpty(table.TrainsOnMovingTable);
                TimetableTurntableControlSaveState approach = await control.Snapshot().ConfigureAwait(false);
                Assert.AreEqual(train.Number, approach.TrainNumber);
                Assert.IsTrue(approach.FrontOnBoard);
                Assert.IsFalse(approach.RearOnBoard);
                Assert.IsTrue(approach.TableRelativeCarPositions.IsDefault);
            }

            control.RemoveTrainFromTurntable();
            Assert.IsFalse(table.InUse);
            Assert.IsEmpty(table.TrainsOnMovingTable);
            Assert.AreSequenceEqual(expectedArray2917, table.WaitingTrains);
            Assert.AreEqual(18f, (await train.Snapshot().ConfigureAwait(false)).TrainMaximumSpeed);

            SimulatorSaveState reordered = save.Payload.Simulator with
            {
                MovingTables = [.. save.Payload.Simulator.MovingTables.Reverse()],
            };
            InvalidDataException orderError = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RestoreTimetableAsync(source, reordered, token)).ConfigureAwait(false);
            Assert.Contains("table order or identities have changed", orderError.Message, StringComparison.Ordinal);

            void AssertCarPoseAt(float angle)
            {
                Matrix actual = train.Cars[0].WorldPosition.XNAMatrix;
                Matrix expected = entryCar * Matrix.Invert(bridgeOrigin) * Matrix.CreateRotationY(angle) * bridgeOrigin;
                Assert.AreEqual(0f, Vector3.Distance(expected.Translation, actual.Translation), 0.0001f);
                Assert.AreEqual(0f, Vector3.Distance(expected.Forward, actual.Forward), 0.0001f);
            }
        }

        private static async Task<Simulation> RestoreTimetableAsync(Simulation source, SimulatorSaveState state, CancellationToken token)
        {
            Simulation simulator = await Simulation.CreateAsync(source.UserSettings, source.RouteModel, token).ConfigureAwait(false);
            simulator.BeforeRestore(source.PathName, source.InitialLocation);
            await simulator.Restore(state).ConfigureAwait(false);
            return simulator;
        }
    }
}