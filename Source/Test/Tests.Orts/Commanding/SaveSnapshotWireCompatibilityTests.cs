using System;
using System.Collections.ObjectModel;
using System.Security.Cryptography;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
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
        [TestMethod]
        public void SnapshotBytesMatchBeforeNativeSaveOwnershipMove()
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
            SimulatorSaveState simulator = new SimulatorSaveState
            {
                ClockTime = Clock,
                SignalEnvironmentSaveState = new SignalEnvironmentSaveState
                {
                    TrackCircuitSectionsCount = 1,
                    TrackCircuitSections = new Collection<TrackCircuitSectionSaveState>
                    {
                        new TrackCircuitSectionSaveState
                        {
                            Index = 9,
                            ActivePins = new TrackCircuitPinSaveState[,]
                            {
                                { new TrackCircuitPinSaveState { Link = -1, Direction = (TrackDirection)(-1) }, new TrackCircuitPinSaveState { Link = 17, Direction = TrackDirection.Ahead } },
                                { new TrackCircuitPinSaveState { Link = 23, Direction = TrackDirection.Reverse }, new TrackCircuitPinSaveState { Link = 31, Direction = TrackDirection.Ahead } },
                            },
                        },
                    },
                },
                TimetableTrains = new Collection<TrainSaveState>
                {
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
                        ServiceTrafficItemSaveStates = new Collection<ServiceTrafficItemSaveState>
                        {
                            new ServiceTrafficItemSaveState { ArrivalTime = 320, DepartureTime = 345, Distance = 225.5f, PlatformId = 14 },
                            new ServiceTrafficItemSaveState { ArrivalTime = 390, DepartureTime = 405, Distance = 575.25f, PlatformId = 27 },
                        },
                        AiTrainSaveState = new AiTrainSaveState
                        {
                            TrafficItemSaveStates = new Collection<TrafficItemSaveState>
                            {
                                new TrafficItemSaveState { Efficiency = 0.625f, PlatformStartId = 14 },
                                new TrafficItemSaveState { Efficiency = 0.875f, PlatformStartId = 27 },
                            },
                        },
                    },
                },
            };
            GameSaveState game = new GameSaveState
            {
                GameVersion = "fixture-v1",
                Route = "Fixture Route",
                Path = "Fixture Path",
                GameTime = 42.75,
                RealSaveTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
                InitialLocation = initialLocation,
                PlayerLocation = new WorldLocation(4, -4, -5.5f, 2.25f, 7.75f),
                SimulatorSaveState = simulator,
                ProfileSelections = selections,
            };
            Guid sessionId = new Guid("00112233-4455-6677-8899-aabbccddeeff");
            Guid baselineId = new Guid("12345678-1234-5678-9abc-def012345678");
            JournalSegmentBaseline baseline = new JournalSegmentBaseline(sessionId, baselineId, Clock, "fixture-folder/fixture-route", selections, simulator, game.GameTime)
            {
                PathName = game.Path,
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

            // Produced with the legacy DTOs on development at f2f24c55a. Journal hashes cover the embedded payload, not file framing.
            Assert.AreEqual("a996e2564bdc9b371dc8c24c71d0af85f930f4b373f7d72e7905e5d415900eea", Hash(MemoryPackSerializer.Serialize(game)), nameof(GameSaveState));
            Assert.AreEqual("6aa950e8f84e80ffb68e7a010d5756e2676500bfb5d2eb97558c1f4b5d9a3829", Hash(MemoryPackSerializer.Serialize(simulator)), nameof(SimulatorSaveState));
            Assert.AreEqual("71103e2f0bcf2f35b81e9b7165f7e7a8385c3b8afe1759d3ceaadc845f77069e", Hash(JournalSnapshotFile.Freeze(baseline)), nameof(JournalSegmentBaseline));
            Assert.AreEqual("f3da629f3ddef045a6d0f8b5778052f6964269061ff73030a07e669696c3eac4", Hash(JournalRecoverySnapshotFile.Freeze(recovery)), nameof(JournalRecoverySnapshot));
        }

        private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}