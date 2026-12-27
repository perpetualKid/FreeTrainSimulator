using System;
using System.Collections.Generic;
using System.Linq;

using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class WorldSaveSnapshotWireTests
    {
        private static readonly int[] ExpectedStationKeys = [71, 3];
        private static readonly string[] ExpectedPoolKeys = ["Zulu", "alpha"];

        [TestMethod]
        public void GameSaveStateOwnsItsLaunchSelections()
        {
            ProfileSelectionsModel live = new ProfileSelectionsModel { RouteId = "route", PathId = "path" };
            GameSaveState snapshot = new GameSaveState { ProfileSelections = live };
            live.RouteId = "changed-live-route";
            ProfileSelectionsModel resumed = snapshot.ProfileSelections;
            resumed.PathId = "changed-restored-path";

            GameSaveState decoded = MemoryPackSerializer.Deserialize<GameSaveState>(MemoryPackSerializer.Serialize(snapshot));
            Assert.AreEqual("route", decoded.ProfileSelections.RouteId);
            Assert.AreEqual("path", decoded.ProfileSelections.PathId);
        }

        [TestMethod]
        public void MovingTableKeepsWaitQueueAndOccupancyOrder()
        {
            MovingTableSaveState snapshot = new MovingTableSaveState
            {
                Index = 17,
                TrainsOnTable = [new TrainOnTableItem(31, true, false), new TrainOnTableItem(9, false, true)],
                WaitingTrains = [8, 2, 11],
                ForwardConnection = new ConnectionItem(true, true, 6),
                TargetOffset = 2.5f,
            };

            byte[] bytes = MemoryPackSerializer.Serialize(snapshot);
            MovingTableSaveState restored = MemoryPackSerializer.Deserialize<MovingTableSaveState>(bytes);
            SnapshotAssert.AreEquivalent(snapshot, restored);
            Assert.AreSequenceEqual(snapshot.TrainsOnTable.ToArray(), restored.TrainsOnTable.ToArray());
            Assert.AreSequenceEqual(snapshot.WaitingTrains.ToArray(), restored.WaitingTrains.ToArray());
        }

        [TestMethod]
        public void MovingTablePaddingDoesNotMaskChangesToOccupancy()
        {
            // Two representations of the same unmanaged item: int, two flags, two padding bytes.
            TrainOnTableItem first = MemoryPackSerializer.Deserialize<TrainOnTableItem>(new byte[] { 31, 0, 0, 0, 1, 0, 0, 0 });
            TrainOnTableItem second = MemoryPackSerializer.Deserialize<TrainOnTableItem>(new byte[] { 31, 0, 0, 0, 1, 0, 0xA5, 0x5A });
            MovingTableSaveState expected = new MovingTableSaveState { TrainsOnTable = [first] };
            MovingTableSaveState restored = new MovingTableSaveState { TrainsOnTable = [second] };
            SnapshotAssert.AreEquivalent(expected, restored);

            MovingTableSaveState changed = restored with { TrainsOnTable = [new TrainOnTableItem(31, false, true)] };
            SimulatorSaveState starting = new SimulatorSaveState { MovingTables = [expected] };
            Assert.IsTrue(JournalHandoffSnapshot.Matches(starting, new SimulatorSaveState { MovingTables = [restored] }));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, new SimulatorSaveState { MovingTables = [changed] }));
            AssertFailedException failure = Assert.ThrowsExactly<AssertFailedException>(() => SnapshotAssert.AreEquivalent(expected, changed));
            Assert.Contains("TrainsOnTable[0]", failure.Message);
        }

        [TestMethod]
        public void HandoffDistinguishesMissingValuesAndQueueOrder()
        {
            MovingTableSaveState table = new MovingTableSaveState { WaitingTrains = [8, 2] };
            SimulatorSaveState starting = new SimulatorSaveState { MovingTables = [table] };
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, starting with { Trains = [] }));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, starting with { MovingTables = [table with { TurntableFrameRate = 0 }] }));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, starting with { MovingTables = [table with { WaitingTrains = [2, 8] }] }));
        }

        [TestMethod]
        public void HandoffComparesPinShapeCellsLocksAndMapValues()
        {
            static SimulatorSaveState Capture(int rows, int link, int train, int reference)
            {
#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional
                TrackCircuitPinSaveState[,] pins = new TrackCircuitPinSaveState[rows, 2 / rows];
#pragma warning restore CA1814 // Prefer jagged arrays over multidimensional
                pins[0, 0] = new TrackCircuitPinSaveState { Link = link };
                return new SimulatorSaveState
                {
                    SignalEnvironmentSaveState = new SignalEnvironmentSaveState
                    {
                        TrackCircuitSections = [new TrackCircuitSectionSaveState { ActivePins = new TrackCircuitPinMatrix(pins) }],
                        Signals = [new SignalSaveState { LockedTrains = [(3, train)] }],
                        DeadlockReferences = SaveStateMap<int, int>.Capture(new Dictionary<int, int> { [4] = reference }),
                    },
                };
            }

            SimulatorSaveState starting = Capture(1, 7, 8, 9);
            Assert.IsTrue(JournalHandoffSnapshot.Matches(starting, Capture(1, 7, 8, 9)));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, Capture(2, 7, 8, 9)));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, Capture(1, 0, 8, 9)));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, Capture(1, 7, 0, 9)));
            Assert.IsFalse(JournalHandoffSnapshot.Matches(starting, Capture(1, 7, 8, 0)));
        }

        [TestMethod]
        public void SimulatorRootMapsKeepWireOrder()
        {
            Dictionary<int, ContainerStationSaveState> stations = new Dictionary<int, ContainerStationSaveState>
            {
                [71] = new ContainerStationSaveState { ContainerStationId = 71 },
                [3] = new ContainerStationSaveState { ContainerStationId = 3 },
            };
            Dictionary<string, TimetablePoolSaveState> pools = new Dictionary<string, TimetablePoolSaveState>(StringComparer.OrdinalIgnoreCase)
            {
                ["Zulu"] = new TimetablePoolSaveState(),
                ["alpha"] = new TimetablePoolSaveState(),
            };
            SimulatorSaveState snapshot = new SimulatorSaveState
            {
                ContainerStations = SaveStateMap<int, ContainerStationSaveState>.Capture(stations),
                TimeTablePools = SaveStateMap<string, TimetablePoolSaveState>.Capture(pools),
            };
            stations.Clear();
            pools.Clear();
            Dictionary<string, TimetablePoolSaveState> detached = snapshot.TimeTablePools.ToDictionary();
            Assert.IsTrue(detached.Remove("ZULU"));
            Assert.IsTrue(snapshot.TimeTablePools.ContainsKey("ZULU"));

            byte[] bytes = MemoryPackSerializer.Serialize(snapshot);
            SimulatorSaveState restored = MemoryPackSerializer.Deserialize<SimulatorSaveState>(bytes);
            SnapshotAssert.AreEquivalent(snapshot, restored);
            Assert.AreSequenceEqual(ExpectedStationKeys, restored.ContainerStations.Keys);
            Assert.AreSequenceEqual(ExpectedPoolKeys, restored.TimeTablePools.Keys);
        }

        [TestMethod]
        public void SimulatorRootMapsDistinguishEmptyFromMissing()
        {
            SimulatorSaveState emptyStations = new SimulatorSaveState
            {
                ContainerStations = SaveStateMap<int, ContainerStationSaveState>.Capture(new Dictionary<int, ContainerStationSaveState>()),
            };
            SimulatorSaveState restoredStations = MemoryPackSerializer.Deserialize<SimulatorSaveState>(MemoryPackSerializer.Serialize(emptyStations));
            Assert.AreEqual(0, restoredStations.ContainerStations.Count);
            Assert.IsNull(restoredStations.TimeTablePools);

            SimulatorSaveState emptyPools = new SimulatorSaveState
            {
                TimeTablePools = SaveStateMap<string, TimetablePoolSaveState>.Capture(new Dictionary<string, TimetablePoolSaveState>()),
            };
            SimulatorSaveState restoredPools = MemoryPackSerializer.Deserialize<SimulatorSaveState>(MemoryPackSerializer.Serialize(emptyPools));
            Assert.IsNull(restoredPools.ContainerStations);
            Assert.AreEqual(0, restoredPools.TimeTablePools.Count);
        }
    }
}