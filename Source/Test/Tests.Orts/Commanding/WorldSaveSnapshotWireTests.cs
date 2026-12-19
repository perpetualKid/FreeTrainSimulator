using System;
using System.Linq;
using System.Security.Cryptography;

using FreeTrainSimulator.Models.SaveState;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public sealed class WorldSaveSnapshotWireTests
    {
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