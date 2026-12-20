using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;

using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public sealed class WorldSaveSnapshotWireTests
    {
        private static readonly int[] ExpectedStationKeys = [71, 3];
        private static readonly string[] ExpectedPoolKeys = ["Zulu", "alpha"];

        [TestMethod]
        public void GameSavePayloadOwnsItsLaunchSelections()
        {
            ProfileSelectionsModel live = new ProfileSelectionsModel { RouteId = "route", PathId = "path" };
            GameSavePayload snapshot = new GameSavePayload { ProfileSelections = live };
            live.RouteId = "changed-live-route";
            ProfileSelectionsModel resumed = snapshot.ProfileSelections;
            resumed.PathId = "changed-restored-path";

            GameSavePayload decoded = MemoryPackSerializer.Deserialize<GameSavePayload>(MemoryPackSerializer.Serialize(snapshot));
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
            Assert.AreEqual("6f77a6b0a0eea0c8ef64b0c29ccd42db2e73f15e16eee6d00f867f218f84c789", Convert.ToHexStringLower(SHA256.HashData(bytes)));
            MovingTableSaveState restored = MemoryPackSerializer.Deserialize<MovingTableSaveState>(bytes);
            Assert.AreSequenceEqual(snapshot.TrainsOnTable.ToArray(), restored.TrainsOnTable.ToArray());
            Assert.AreSequenceEqual(snapshot.WaitingTrains.ToArray(), restored.WaitingTrains.ToArray());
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
            Assert.AreEqual("b949e5a03f4b76958745e5fbadeb8e063b475b68c160fedc015f7fe5268c82c4", Convert.ToHexStringLower(SHA256.HashData(bytes)));
            SimulatorSaveState restored = MemoryPackSerializer.Deserialize<SimulatorSaveState>(bytes);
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