using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Track;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public sealed class SaveSnapshotWireCompatibilityTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        // SHA-256 captured before the migration at 9fccb4b3d.
        public void TrainBundleKeepsOrderedMapsAndOptionalCollectionsOnTheWire()
        {
            TrainSaveState snapshot = new TrainSaveState
            {
                LastPassedSignals = [31, 7],
                PassedSignalSpeedsEntries = SaveStateMap.Freeze(new Dictionary<int, float> { [31] = 8.5f, [7] = 11 }),
                DeadlockInfoEntries = SaveStateMap.FreezeDeadlocks(new Dictionary<int, List<Dictionary<int, int>>>
                {
                    [31] = [new Dictionary<int, int> { [53] = 4, [3] = 2 }, null, []],
                    [7] = null,
                    [2] = [],
                }),
                LastStationStop = new StationStopSaveState
                {
                    ConnectionsWaiting = [53, 3],
                    ConnectionsAwaitedEntries = SaveStateMap.Freeze(new Dictionary<int, int> { [53] = 11, [3] = 14 }),
                    ConnnectionDetailsEntries = SaveStateMap.Freeze(new Dictionary<int, WaitInfoSaveState> { [53] = new WaitInfoSaveState { TrainNumber = 53 }, [3] = null }),
                },
                AiTrainSaveState = new AiTrainSaveState { TrafficItemSaveStates = [] },
                TimetableTrainSaveState = new TimetableTrainSaveState
                {
                    WaitInfoSaveStates = default,
                    ActiveDetaches = [12, 4],
                    SpeedSettings = [2.5f, null, 3.25f],
                    NeedAttachEntries = SaveStateMap.FreezeCollections(new Dictionary<int, Collection<int>> { [12] = [21, 22], [3] = [], [2] = null }),
                    DetachInfoSaveStatesEntries = SaveStateMap.FreezeCollections(new Dictionary<int, Collection<DetachInfoSaveState>>
                    {
                        [12] = [new DetachInfoSaveState { DetachConsists = ["first", "second"] }],
                        [3] = [],
                    }),
                },
            };

            byte[] bytes = MemoryPackSerializer.Serialize(snapshot);
            byte[] roundTrip = MemoryPackSerializer.Serialize(MemoryPackSerializer.Deserialize<TrainSaveState>(bytes));

            Assert.AreSequenceEqual(bytes, roundTrip);
            Assert.AreEqual("6e390ac2b1812647c429ffd2e739f75d1887b638526e88b76534c18a84116d46", Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }

        [TestMethod]
        // Includes the trailing optional driving-session descriptor in the save header and journal baseline.
        [DataRow(false, false, false, "3a88d97b4cf5bfa56d049409229e563373991fed46cff55c7f3cc6a76a851e65", "f93789b209bef88e039b4ded8a65a62a018252671bd8e02b22cc70d42cc1fdf7")]
        [DataRow(true, false, false, "921d9992e637a4663e92aaf8d0d04b60827c1c433fae478bd3392bed5530b5a1", "d3f51a1d18036ebcf9a5f876bd46a1cdf6d7351bdb4c0ec982c5e5251fb7a405")]
        [DataRow(true, true, false, "af2d646a32245301a6e0803bf145d9402d5f7293b3480cba247a984f21c2fb17", "d10f9623776c9b1517227de1d1745c55ccebc2c9a1e5d9a400fc48bbc1af4317")]
        [DataRow(false, false, true, "55718c8479fb172a4d01f28541d90ca586636195aa87d58e6363d034ffb57a21", "bfa0a398d48c749af1f0610b8af3f3f81ff29f5ba6d10ade17ae195711539f8c")]
        public async Task SaveAndContinueKeepWireLayoutAsync(bool includeCab, bool includeWeather, bool includeActivity, string expectedSaveHash, string expectedContinueHash)
        {
            CameraSaveState camera = new CameraSaveState
            {
                Location = new WorldLocation(3, -4, 1.5f, 2.25f, -3.75f),
                FieldOfView = 67.5f,
                TargetLocation = new WorldLocation(-2, 7, -10.5f, 6.25f, 20.75f),
                AttachedTrainCarIndex = 4,
                Distance = 32.5f,
                BrowseTracking = true,
                BrowseForward = true,
                BrowseBackward = true,
                TrackingPosition = new Vector3(1.25f, 2.5f, -3.75f),
                TrackingRotation = new Vector3(4.25f, -5.5f, 6.75f),
                TrackingRotationStart = new Vector3(-7.25f, 8.5f, 9.75f),
                SideLocation = 2,
                UsingRearCab = true,
                CurrentViewPoint = 3,
                PreviousViewPoint = 5,
                CarId = "camera-fixture-car",
                MovementAccumulator = new Vector3(10.25f, -11.5f, 12.75f),
                TracksideAnchor = new WorldLocation(8, 9, 33.5f, -45.25f, 55.75f),
                TracksideAltitudeOffset = 15.5f,
            };
            CameraSaveState secondCamera = camera with { FieldOfView = 42 };
            ViewerSaveState viewer = new ViewerSaveState
            {
                CurrentCamera = camera,
                CameraStates = includeCab ? [camera, secondCamera] : [camera],
                FreeRoamCameraStates = includeCab ? [secondCamera, camera] : [camera],
                CabState2D = includeCab ? new CabRendererSaveState { ActiveScreens = ["engine", "---"] } : null,
                CabState3D = includeCab ? new CabRendererSaveState() : null,
                WeatherState = includeWeather ? CreateWeatherFixture() : null,
            };
            SimulatorSaveState simulator = new SimulatorSaveState { ClockTime = 42, Activity = includeActivity ? CreateActivityFixture() : null };
            ActivityEvaluationState evaluation = includeActivity ? new ActivityEvaluationState { CouplerBreaks = 2, DistanceTravelled = 12.5, AutoPilotRunning = true, AutoPilotTime = 27.25 } : null;
            ProfileSelectionsModel selections = new ProfileSelectionsModel
            {
                ActivityType = includeActivity ? ActivityType.Activity : ActivityType.Explorer,
                ActivityId = includeActivity ? "fixture-activity" : null,
                FolderName = "fixture-folder",
                RouteId = "fixture-route",
                PathId = "fixture-path",
                WagonSetId = "fixture-consist",
            };
            GameSaveState save = new GameSaveState
            {
                Metadata = new GameSaveHeader { Route = "Fixture", GameTime = 42, DebriefEvaluation = includeActivity },
                Payload = new GameSavePayload { Simulator = simulator, Viewer = viewer, ProfileSelections = selections, Evaluation = evaluation },
            };
            JournalContinueSnapshot cleanClose = new JournalContinueSnapshot
            {
                Baseline = new JournalSegmentBaseline(new Guid("00112233-4455-6677-8899-aabbccddeeff"), new Guid("12345678-1234-5678-9abc-def012345678"),
                    42, "fixture-folder/fixture-route", selections, simulator, 43)
                {
                    PathName = "Fixture Path",
                    InitialLocation = camera.Location,
                },
                Viewer = viewer,
                SegmentCount = 2,
                BatchNumber = 3,
                InputSequence = 4,
                GameSpeed = 1.25f,
                HistoryDigest = [.. SHA256.HashData("camera-fixture-history"u8)],
            };

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-camera-wire-");
            try
            {
                string savePath = Path.Combine(directory.FullName, "camera.save");
                string continuePath = Path.Combine(directory.FullName, RecoveryCatalog.ContinueSnapshotName);
                byte[] signature = RecoveryCatalog.ContinueSnapshotSignature.ToArray();
                await GameSaveFile.PublishNewAsync(savePath, save, token).ConfigureAwait(false);
                await JournalSnapshotFile.PublishAsync(continuePath, signature, JournalSnapshotFile.Freeze(cleanClose), overwrite: false, token).ConfigureAwait(false);

                string saveHash = Hash(await File.ReadAllBytesAsync(savePath, token).ConfigureAwait(false));
                string continueHash = Hash(await File.ReadAllBytesAsync(continuePath, token).ConfigureAwait(false));
                Assert.AreEqual(expectedSaveHash, saveHash, "FTSSAVE file");
                Assert.AreEqual(expectedContinueHash, continueHash, "Continue snapshot file");

                GameSaveState restoredSave = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                JournalContinueSnapshot restoredClose = await JournalSnapshotFile.ReadAsync<JournalContinueSnapshot>(continuePath, signature, token).ConfigureAwait(false);
                AssertViewerState(restoredSave.Payload.Viewer);
                AssertViewerState(restoredClose.Viewer);
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(simulator.Activity), MemoryPackSerializer.Serialize(restoredSave.Payload.Simulator.Activity));
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(simulator.Activity), MemoryPackSerializer.Serialize(restoredClose.Baseline.Snapshot.Activity));
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(evaluation), MemoryPackSerializer.Serialize(restoredSave.Payload.Evaluation));

                void AssertViewerState(ViewerSaveState restored)
                {
                    Assert.AreEqual(camera, restored.CurrentCamera);
                    Assert.AreSequenceEqual(viewer.CameraStates.ToArray(), restored.CameraStates.ToArray());
                    Assert.AreSequenceEqual(viewer.FreeRoamCameraStates.ToArray(), restored.FreeRoamCameraStates.ToArray());
                    if (includeCab)
                    {
                        Assert.AreSequenceEqual(viewer.CabState2D.ActiveScreens.ToArray(), restored.CabState2D.ActiveScreens.ToArray());
                        Assert.IsEmpty(restored.CabState3D.ActiveScreens);
                    }
                    Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(viewer.WeatherState), MemoryPackSerializer.Serialize(restored.WeatherState));
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static ActivitySaveState CreateActivityFixture() => new ActivitySaveState
        {
            Tasks =
            [
                new ActivityTaskSaveState { Message = "First stop", ScheduledArrival = TimeSpan.FromSeconds(40), ActualArrival = TimeSpan.FromSeconds(42), PlatformEnd1 = 10, PlatformEnd2 = 11, Arrived = true },
                new ActivityTaskSaveState { Message = "Second stop", ScheduledArrival = TimeSpan.FromSeconds(75), PlatformEnd1 = 16, PlatformEnd2 = 17 },
            ],
            Events =
            [
                new ActivityEventSaveState { TimesTriggered = 2, Enabled = true, ActivationLevel = 1 },
                new ActivityEventSaveState { ActivationLevel = 3 },
            ],
            CurrentTask = 1,
            TriggeredEvent = 0,
            DeferredCompletionEvent = 1,
            StartTime = 17,
        };

        private static WeatherSaveState CreateWeatherFixture()
        {
            DynamicWeatherSaveState dynamicWeather = new DynamicWeatherSaveState
            {
                Overcast = new DynamicWeatherPropertyState { Value = 0.5f },
                Fog = new DynamicWeatherPropertyState { Timer = 21.75 },
                PrecipitationIntensity = new DynamicWeatherPropertyState { ChangeRate = 0.25f },
                PrecipitationLiquidity = new DynamicWeatherPropertyState { TransitionTime = 12 },
                FogDistanceIncreasing = true,
                StableWeatherTimer = 17.25,
                PrecipitationIntensityDelayTimer = 28.5,
            };
            return new WeatherSaveState
            {
                WeatherType = WeatherType.Rain,
                RandomizeWeather = true,
                FogVisibilityDistance = 300,
                OvercastFactor = 0.75f,
                PrecipitationIntensity = 0.5f,
                PrecipitationLiquidity = 1,
                WindDirection = 1.25f,
                WindSpeed = new Microsoft.Xna.Framework.Vector2(3.5f, -2.25f),
                DynamicWeather = dynamicWeather,
                AutomaticWeather = new AutomaticWeatherSaveState
                {
                    FogConditions =
                    [
                        new WeatherConditionFogSaveState { Time = 61, SetTime = 9, LiftTime = 17, Visibility = 250, Overcast = 0.5f },
                        new WeatherConditionFogSaveState { Time = 133, Visibility = 400 },
                    ],
                    OvercastConditions = [],
                    PrecipitationConditions =
                    [
                        new WeatherConditionPrecipitationSaveState
                        {
                            Time = 211,
                            PrecipitationWeatherType = WeatherType.Snow,
                            Densitiy = 0.5f,
                            Probability = 0.75f,
                            Spread = 4,
                            OvercastCondition = new WeatherConditionOvercastSaveState { Time = 203, Overcast = 0.875f, Variation = 0.125f, RateOfChange = 0.25f, Visibility = 850 },
                        },
                    ],
                    ActiveIndex = 1,
                    NextChangeTime = 211,
                    PrecipitationTotalSpread = 5,
                    OvercastCloudCover = 0.875f,
                },
            };
        }

        [TestMethod]
        public void CameraCollectionWireFormatDistinguishesNullFromEmpty()
        {
            byte[] missing = MemoryPackSerializer.Serialize<Collection<CameraSaveState>>(null);
            byte[] empty = MemoryPackSerializer.Serialize(new Collection<CameraSaveState>());

            Assert.AreSequenceEqual(missing, MemoryPackSerializer.Serialize(default(ImmutableArray<CameraSaveState>)));
            Assert.AreSequenceEqual(empty, MemoryPackSerializer.Serialize(ImmutableArray<CameraSaveState>.Empty));
            Assert.IsTrue(MemoryPackSerializer.Deserialize<ImmutableArray<CameraSaveState>>(missing).IsDefault);
            ImmutableArray<CameraSaveState> emptyStates = MemoryPackSerializer.Deserialize<ImmutableArray<CameraSaveState>>(empty);
            Assert.IsFalse(emptyStates.IsDefault);
            Assert.IsEmpty(emptyStates);
        }

        [TestMethod]
        public void WeatherConditionGroupsPreserveAbsentAndEmpty()
        {
            AutomaticWeatherSaveState original = new AutomaticWeatherSaveState { OvercastConditions = [] };
            AutomaticWeatherSaveState restored = MemoryPackSerializer.Deserialize<AutomaticWeatherSaveState>(MemoryPackSerializer.Serialize(original));

            Assert.IsTrue(restored.FogConditions.IsDefault);
            Assert.IsFalse(restored.OvercastConditions.IsDefault);
            Assert.IsEmpty(restored.OvercastConditions);
            Assert.IsTrue(restored.PrecipitationConditions.IsDefault);
        }

        [TestMethod]
        public async Task SnapshotBytesMatchBeforeNativeSaveOwnershipMoveAsync()
        {
            const double Clock = 12345.625;
            WorldLocation initialLocation = new WorldLocation(3, -4, 1.5f, 2.25f, -3.75f);
            ProfileSelectionsModel selections = new ProfileSelectionsModel
            {
                ActivityType = ActivityType.Explorer,
                FolderName = "fixture-folder",
                RouteId = "fixture-route",
                PathId = "fixture-path",
                WagonSetId = "fixture-consist",
            };
#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional
            SimulatorSaveState simulator = new SimulatorSaveState
            {
                ClockTime = Clock,
                SignalEnvironmentSaveState = new SignalEnvironmentSaveState
                {
                    TrackCircuitSectionsCount = 1,
                    TrackCircuitSections =
                    [
                        new TrackCircuitSectionSaveState
                        {
                            Index = 9,
                            ActivePins = new TrackCircuitPinMatrix(new TrackCircuitPinSaveState[,]
                            {
                                { new TrackCircuitPinSaveState { Link = -1, Direction = (TrackDirection)(-1) }, new TrackCircuitPinSaveState { Link = 17, Direction = TrackDirection.Ahead } },
                                { new TrackCircuitPinSaveState { Link = 23, Direction = TrackDirection.Reverse }, new TrackCircuitPinSaveState { Link = 31, Direction = TrackDirection.Ahead } },
                            }),
                        },
                    ],
                },
                TimetableTrains =
                [
                    new TrainSaveState
                    {
                        TrainNumber = 42,
                        TrainName = "fixture-train",
                        TravellerSaveState = new TrackTravellerSaveState
                        {
                            TrackNodeIndex = 17,
                            SectionIndex = 3,
                            SectionOffset = 19.25,
                            Direction = TrackDirection.Reverse,
                            TrackDataBaseType = TrackDataBaseType.Road,
                        },
                        TimetableTrainSaveState = new TimetableTrainSaveState
                        {
                            DelayedStarts =
                            [
                                new TimetableStartDelaySaveState { FixedPart = 13, RandomPart = 7 },
                                new TimetableStartDelaySaveState { FixedPart = 29, RandomPart = 11 },
                            ],
                        },
                        ServiceTrafficTime = 300,
                        ServiceTrafficItemSaveStates =
                        [
                            new ServiceTrafficItemSaveState { ArrivalTime = 320, DepartureTime = 345, Distance = 225.5f, PlatformId = 14 },
                            new ServiceTrafficItemSaveState { ArrivalTime = 390, DepartureTime = 405, Distance = 575.25f, PlatformId = 27 },
                        ],
                        AiTrainSaveState = new AiTrainSaveState
                        {
                            TrafficItemSaveStates =
                            [
                                new TrafficItemSaveState { Efficiency = 0.625f, PlatformStartId = 14 },
                                new TrafficItemSaveState { Efficiency = 0.875f, PlatformStartId = 27 },
                            ],
                        },
                    },
                ],
            };
#pragma warning restore CA1814 // Prefer jagged arrays over multidimensional
            Guid sessionId = new Guid("00112233-4455-6677-8899-aabbccddeeff");
            Guid baselineId = new Guid("12345678-1234-5678-9abc-def012345678");
            JournalSegmentBaseline baseline = new JournalSegmentBaseline(sessionId, baselineId, Clock, "fixture-folder/fixture-route", selections, simulator, 42.75)
            {
                PathName = "Fixture Path",
                InitialLocation = initialLocation,
            };
            Guid interaction = new Guid("87654321-4321-8765-cba9-876543210fed");
            TrainBrakeMotionState motion = new TrainBrakeMotionState(0.25f, 0.375f, 1, 1, null, false);
            TrainBrakeCaptureState brake = new TrainBrakeCaptureState(
                new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(interaction, Clock - 1, Clock - 1, ContinuousInteractionPhase.Started, false, ContinuousInteractionEndReason.None), motion),
                new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(interaction, Clock - 1, Clock, ContinuousInteractionPhase.Progress, false, ContinuousInteractionEndReason.None), motion),
                null);
            JournalCheckpoint checkpoint = new JournalCheckpoint(sessionId, baselineId, 2, Clock, brake);
            JournalRecoverySnapshot recovery = new JournalRecoverySnapshot(checkpoint, baseline.RouteHierarchy, baseline.PathName, initialLocation, simulator);

            // Unchanged payload hashes were produced with the legacy DTOs at f2f24c55a.
            byte[] simulatorBytes = MemoryPackSerializer.Serialize(simulator);
            Assert.AreEqual("6aa950e8f84e80ffb68e7a010d5756e2676500bfb5d2eb97558c1f4b5d9a3829", Hash(simulatorBytes), nameof(SimulatorSaveState));
            byte[] baselineBytes = JournalSnapshotFile.Freeze(baseline);
            Assert.AreEqual("ca6e06289762fe21a29d91fe3c79cdd88f58b42edd4ef7c6380d58ff0a23bab4", Hash(baselineBytes), nameof(JournalSegmentBaseline));
            Assert.AreEqual("f3da629f3ddef045a6d0f8b5778052f6964269061ff73030a07e669696c3eac4", Hash(JournalRecoverySnapshotFile.Freeze(recovery)), nameof(JournalRecoverySnapshot));

            // The pre-change hash pins the exact bytes, independent of the current reader's acceptance.
            Assert.AreEqual(byte.MaxValue, baselineBytes[^1]); // MemoryPack null object header for DrivingSession.
            byte[] previousBaselineBytes = baselineBytes[..^1];
            previousBaselineBytes[0]--;
            Assert.AreEqual("71103e2f0bcf2f35b81e9b7165f7e7a8385c3b8afe1759d3ceaadc845f77069e", Hash(previousBaselineBytes));
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-previous-baseline-");
            try
            {
                string path = Path.Combine(directory.FullName, "0001.baseline");
                CancellationToken token = TestContext.CancellationToken;
                await JournalSnapshotFile.PublishAsync(path, RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), previousBaselineBytes, overwrite: false, token).ConfigureAwait(false);
                JournalSegmentBaseline previousBaseline = await JournalSegmentBaseline.ReadAsync(path, token).ConfigureAwait(false);
                Assert.IsNull(previousBaseline.DrivingSession);
                Assert.AreEqual(baseline.BaselineId, previousBaseline.BaselineId);
                Assert.AreSequenceEqual(simulatorBytes, MemoryPackSerializer.Serialize(previousBaseline.Snapshot));
            }
            finally
            {
                directory.Delete(recursive: true);
            }

            TrainSaveState originalTrain = simulator.TimetableTrains[0];
            TrainSaveState restoredTrain = MemoryPackSerializer.Deserialize<SimulatorSaveState>(simulatorBytes).TimetableTrains[0];
            Assert.AreEqual(originalTrain.TravellerSaveState, restoredTrain.TravellerSaveState);
            Assert.AreSequenceEqual(originalTrain.ServiceTrafficItemSaveStates.ToArray(), restoredTrain.ServiceTrafficItemSaveStates.ToArray());
            Assert.AreSequenceEqual(originalTrain.AiTrainSaveState.TrafficItemSaveStates.ToArray(), restoredTrain.AiTrainSaveState.TrafficItemSaveStates.ToArray());
        }

        private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}