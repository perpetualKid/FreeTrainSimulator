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
using FreeTrainSimulator.Models.Shim;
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
        public void TrainBundleRoundTripsOrderedMapsAndOptionalCollections()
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
            TrainSaveState restored = MemoryPackSerializer.Deserialize<TrainSaveState>(bytes);
            SnapshotAssert.AreEquivalent(snapshot, restored);
            Assert.IsTrue(restored.TimetableTrainSaveState.WaitInfoSaveStates.IsDefault);
            Assert.IsEmpty(restored.AiTrainSaveState.TrafficItemSaveStates);
            Assert.AreSequenceEqual(snapshot.TimetableTrainSaveState.SpeedSettings, restored.TimetableTrainSaveState.SpeedSettings);
        }

        [TestMethod]
        [DataRow(false, false, false)]
        [DataRow(true, false, false)]
        [DataRow(true, true, false)]
        [DataRow(false, false, true)]
        public async Task SaveAndContinueRestoreCapturedStateAsync(bool includeCab, bool includeWeather, bool includeActivity)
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
                Route = "Fixture",
                GameTime = 42,
                DebriefEvaluation = includeActivity,
                Simulator = simulator,
                Viewer = viewer,
                ProfileSelections = selections,
                Evaluation = evaluation,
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
                await save.PublishNewAsync(savePath, token).ConfigureAwait(false);
                await JournalSnapshotFile.PublishAsync(continuePath, signature, JournalSnapshotFile.Freeze(cleanClose), overwrite: false, token).ConfigureAwait(false);

                GameSaveState restoredSave = await GameSaveStateExtensions.ReadSaveAsync(savePath, token).ConfigureAwait(false);
                JournalContinueSnapshot restoredClose = await JournalSnapshotFile.ReadAsync<JournalContinueSnapshot>(continuePath, signature, token).ConfigureAwait(false);
                SnapshotAssert.AreEquivalent(save, restoredSave);
                SnapshotAssert.AreEquivalent(cleanClose, restoredClose);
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
        public void CameraCollectionRoundTripDistinguishesMissingFromEmpty()
        {
            byte[] missing = MemoryPackSerializer.Serialize(default(ImmutableArray<CameraSaveState>));
            byte[] empty = MemoryPackSerializer.Serialize(ImmutableArray<CameraSaveState>.Empty);
            Assert.IsNull(MemoryPackSerializer.Deserialize<Collection<CameraSaveState>>(missing));
            Assert.IsEmpty(MemoryPackSerializer.Deserialize<Collection<CameraSaveState>>(empty));
            Assert.IsTrue(MemoryPackSerializer.Deserialize<ImmutableArray<CameraSaveState>>(missing).IsDefault);
            ImmutableArray<CameraSaveState> emptyStates = MemoryPackSerializer.Deserialize<ImmutableArray<CameraSaveState>>(empty);
            Assert.IsFalse(emptyStates.IsDefault);
            Assert.IsEmpty(emptyStates);
        }

        [TestMethod]
        public void ViewerComparisonIgnoresNullablePaddingButNotMissingValuesOrArrays()
        {
            ViewerSaveState expected = new ViewerSaveState();
            byte[] payload = MemoryPackSerializer.Serialize(expected);
            // The final member is an absent int? with a one-byte flag, three padding bytes and a four-byte value.
            payload.AsSpan(payload.Length - 7, 3).Fill(0xA5);
            ViewerSaveState restored = MemoryPackSerializer.Deserialize<ViewerSaveState>(payload);
            Assert.IsNull(restored.AbovegroundFreeRoamCameraIndex);
            SnapshotAssert.AreEquivalent(expected, restored);

            AssertFailedException value = Assert.ThrowsExactly<AssertFailedException>(() =>
                SnapshotAssert.AreEquivalent(expected, restored with { AbovegroundFreeRoamCameraIndex = 0 }));
            Assert.Contains(nameof(ViewerSaveState.AbovegroundFreeRoamCameraIndex), value.Message);
            AssertFailedException collection = Assert.ThrowsExactly<AssertFailedException>(() =>
                SnapshotAssert.AreEquivalent(expected, restored with { CameraStates = default }));
            Assert.Contains(nameof(ViewerSaveState.CameraStates), collection.Message);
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
        public async Task BaselineAndRecoveryRestoreSimulatorAndCheckpointAsync()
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

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-journal-snapshots-");
            try
            {
                string path = Path.Combine(directory.FullName, "0001.baseline");
                CancellationToken token = TestContext.CancellationToken;
                await baseline.PublishAsync(path, RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), token).ConfigureAwait(false);
                SnapshotAssert.AreEquivalent(baseline, await JournalSegmentBaseline.ReadAsync(path, token).ConfigureAwait(false));

                string recoveryPath = Path.Combine(directory.FullName, "0001.recovery");
                await JournalRecoverySnapshotFile.PublishAsync(recoveryPath, JournalRecoverySnapshotFile.Freeze(recovery), token).ConfigureAwait(false);
                SnapshotAssert.AreEquivalent(recovery, await JournalRecoverySnapshotFile.ReadAsync(recoveryPath, token).ConfigureAwait(false));

                // A baseline without the appended DrivingSession must still restore its preceding members.
                byte[] baselineBytes = JournalSnapshotFile.Freeze(baseline);
                Assert.AreEqual(byte.MaxValue, baselineBytes[^1]);
                byte[] previousBaselineBytes = baselineBytes[..^1];
                previousBaselineBytes[0]--;
                string previousPath = Path.Combine(directory.FullName, "previous.baseline");
                await JournalSnapshotFile.PublishAsync(previousPath, RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), previousBaselineBytes, overwrite: false, token).ConfigureAwait(false);
                SnapshotAssert.AreEquivalent(baseline, await JournalSegmentBaseline.ReadAsync(previousPath, token).ConfigureAwait(false));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}