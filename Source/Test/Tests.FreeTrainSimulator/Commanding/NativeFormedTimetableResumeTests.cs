using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Timetables;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow("shared")]
        [DataRow("simulator-only")]
        [DataRow("ai-only")]
        [DataRow("conflict")]
        public async Task FormedTimetablePlayerResumesAsOneTrainAsync(string membership)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(FormedTimetablePlayerResumesAsOneTrainAsync), [membership], TestContext).ConfigureAwait(false))
                return;

            const int originalServiceNumber = 42;
            const string formedService = "return-service";
            CancellationToken token = TestContext.CancellationToken;
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            Simulation live = await StartSignalExploreAsync(fixture, true, Direction.Forward).ConfigureAwait(false);
            SimulatorSaveState source = await live.Snapshot().ConfigureAwait(false);
            TTTrain timetableDefaults = new TTTrain();

            // Synthesize the post-formation identity over real stock and signalling captured by production code.
            TrainSaveState player = source.Trains.Single() with
            {
                TrainName = formedService,
                TrainControlMode = TrainControlMode.Inactive,
                AiTrainSaveState = new AiTrainSaveState { PlayerLocomotiveIndex = 0, MovementState = AiMovementState.Static },
                TimetableTrainSaveState = new TimetableTrainSaveState
                {
                    OriginalAiTrainNumber = originalServiceNumber,
                    FormedTrainNumber = -1,
                    ActivationTriggerSaveStates = [],
                    ActiveDetaches = [.. timetableDefaults.DetachActive],
                    PickupTrains = [],
                    PickupStaticTrains = [],
                    TransferStationDetailsSaveStatesEntries = [],
                    TransferTrainDetailSateStatesEntries = [],
                    NeedAttachEntries = [],
                    NeedStationTransferEntries = [],
                    NeedTrainTransferEntries = [],
                    DelayedStarts = timetableDefaults.DelayedStartSettings.Select(delay => new TimetableStartDelaySaveState
                    {
                        FixedPart = delay.FixedPart,
                        RandomPart = delay.RandomPart,
                    }).ToImmutableArray(),
                    SpeedSettings = [.. timetableDefaults.SpeedSettings],
                },
            };
            TrainSaveState other = player with
            {
                TrainNumber = 7,
                TrainName = "other-service",
                TrainType = TrainType.Ai,
                TrainCars = [],
                LeadLocomotive = -1,
                OccupiedTracks = [],
                AiTrainSaveState = player.AiTrainSaveState with { PlayerLocomotiveIndex = -1 },
                TimetableTrainSaveState = player.TimetableTrainSaveState with { OriginalAiTrainNumber = 7 },
            };
            TrainSaveState simulatorOnly = other with
            {
                TrainNumber = 8,
                TrainName = "parked-stock",
                TrainType = TrainType.Static,
                AiTrainSaveState = null,
                TimetableTrainSaveState = null,
            };
            int signalSection = live.SignalEnvironment.Signals.Single().TrackCircuitIndex;
            SignalEnvironmentSaveState signalling = source.SignalEnvironmentSaveState;
            TrackCircuitSectionSaveState section = signalling.TrackCircuitSections[signalSection];
            signalling = signalling with
            {
                Signals = [signalling.Signals.Single() with { EnabledTrainNumber = 0 }],
                TrackCircuitSections = signalling.TrackCircuitSections.SetItem(signalSection, section with
                {
                    TrackCircuitState = section.TrackCircuitState with { TrainReservation = new TrainReservationItemSaveState(0, Direction.Forward) },
                }),
            };
            TrainSaveState aiPlayer = membership == "conflict" ? player with { TrainName = "different-service" } : player;
            SimulatorSaveState saved = source with
            {
                TimetableFile = "synthetic.timetable_or",
                Trains = membership == "ai-only" ? [simulatorOnly] : [player, simulatorOnly],
                TimetableTrains = membership == "simulator-only" ? [other] : [other, aiPlayer],
                SignalEnvironmentSaveState = signalling,
            };
            saved = MemoryPackSerializer.Deserialize<SimulatorSaveState>(MemoryPackSerializer.Serialize(saved));

            Simulation resumed = await fixture.CreateSimulatorWithSignal(true, Direction.Forward, token).ConfigureAwait(false);
            resumed.BeforeRestore(live.PathName, live.InitialLocation);
            if (membership == "conflict")
            {
                InvalidDataException exception = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => resumed.Restore(saved).AsTask()).ConfigureAwait(false);
                Assert.Contains("Conflicting active timetable train identity", exception.Message, System.StringComparison.Ordinal);
                return;
            }
            await resumed.Restore(saved).ConfigureAwait(false);

            int[] expectedTrainOrder = membership == "ai-only" ? [0, 7, 8] : [0, 8, 7];
            Assert.AreSequenceEqual(expectedTrainOrder, resumed.Trains.Select(train => train.Number));
            int[] expectedAiOrder = membership == "simulator-only" ? [7] : [7, 0];
            Assert.AreSequenceEqual(expectedAiOrder, resumed.AI.AITrains.Select(train => train.Number));
            TTTrain canonical = Assert.IsInstanceOfType<TTTrain>(resumed.Trains[0]);
            Assert.AreSame(canonical, resumed.OriginalPlayerTrain);
            Assert.AreSame(canonical, resumed.TrainDictionary[0]);
            Assert.AreSame(canonical, resumed.NameDictionary[formedService]);
            Assert.AreEqual(originalServiceNumber, canonical.OrgAINumber);
            Assert.AreSame(canonical, resumed.Trains.GetTrainByNumber(originalServiceNumber));
            Assert.AreSame(resumed.AI, canonical.AI);
            Assert.AreSame(resumed.TrainDictionary[7], resumed.AI.AITrains[0]);
            if (membership != "simulator-only")
                Assert.AreSame(canonical, resumed.AI.AITrains[1]);
            Assert.AreSame(canonical.Cars[0], resumed.PlayerLocomotive);
            Assert.AreSame(canonical, resumed.PlayerLocomotive.Train);

            Assert.IsNotEmpty(canonical.OccupiedTrack);
            Assert.IsTrue(canonical.OccupiedTrack.All(track => track.CircuitState.OccupiedByThisTrain(canonical)));
            Assert.AreSame(canonical, TrackCircuitSection.TrackCircuitList[signalSection].CircuitState.TrainReserved?.Train);
            Assert.AreSame(canonical, resumed.SignalEnvironment.Signals.Single().EnabledTrain?.Train);

            if (membership == "shared")
            {
                // The pending formation handoff removes the new player from AI before inserting it at the front.
                resumed.AI.TrainsToRemoveFromAI.Add(canonical);
                resumed.AI.TrainsToAdd.Add(canonical);
                SimulatorSaveState nextSave = await resumed.Snapshot().ConfigureAwait(false);
                Assert.AreSequenceEqual(expected, nextSave.TimetableTrains.Select(train => train.TrainNumber));
                Assert.AreSame(canonical, resumed.AI.AITrains[0]);
                Assert.IsEmpty(resumed.AI.TrainsToRemoveFromAI);
                resumed.Update(0.125);
                Assert.AreSame(canonical, resumed.PlayerLocomotive.Train);
                Assert.AreSame(canonical, resumed.AI.AITrains.Single(train => train.Number == 0));
                Assert.AreSame(canonical, resumed.Trains.Single(train => train.Number == 0));
            }
        }

        private static readonly int[] expected = new[] { 0, 7 };
    }
}