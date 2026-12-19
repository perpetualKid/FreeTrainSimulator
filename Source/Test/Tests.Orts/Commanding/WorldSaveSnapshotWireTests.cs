using System;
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
    }
}