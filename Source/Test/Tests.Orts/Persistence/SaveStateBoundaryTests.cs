using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Snapshots;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Signalling;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Formats.Msts.Models;
using Orts.Simulation.Physics;
using Orts.Simulation.Signalling;
using Orts.Simulation.Track;

namespace Tests.Orts.Persistence
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class SaveStateBoundaryTests
    {
        private static readonly int[] expectedArray2122 = new[] { 21, 22 };
        private static readonly int[] expectedArray2 = new[] { 2 };
        private static readonly int[] expectedArray3 = new[] { 3 };
        private static readonly int[] expectedArray4 = new[] { 4 };
        private static readonly int[] expectedArray5 = new[] { 5 };

        [TestMethod]
        public async Task TimetableListsAreDetachedFromLiveStateAtCapture()
        {
            Dictionary<int, List<int>> pending = new Dictionary<int, List<int>> { [12] = [21, 22] };

            Dictionary<int, Collection<int>> snapshot = await pending.SnapshotListDictionary().ConfigureAwait(false);
            pending[12].Clear();

            Assert.AreSequenceEqual(expectedArray2122, snapshot[12]);
        }

        [TestMethod]
        public async Task TimetableListsRoundTripIntoIndependentRuntimeLists()
        {
            Dictionary<int, List<int>> pending = new Dictionary<int, List<int>> { [12] = [21, 22], [13] = [], [14] = null };
            TimetableTrainSaveState snapshot = new TimetableTrainSaveState
            {
                NeedAttachEntries = SaveStateMap.FreezeCollections(await pending.SnapshotListDictionary().ConfigureAwait(false)),
                NeedStationTransferEntries = SaveStateMap.FreezeCollections(await pending.SnapshotListDictionary().ConfigureAwait(false)),
            };
            TimetableTrainSaveState saved = MemoryPackSerializer.Deserialize<TimetableTrainSaveState>(MemoryPackSerializer.Serialize(snapshot));
            Dictionary<int, List<int>> first = new Dictionary<int, List<int>>();
            Dictionary<int, List<int>> second = new Dictionary<int, List<int>>();

            await first.RestoreListDictionary(SaveStateMap.ThawCollections(saved.NeedAttachEntries)).ConfigureAwait(false);
            await second.RestoreListDictionary(SaveStateMap.ThawCollections(saved.NeedAttachEntries)).ConfigureAwait(false);
            Assert.AreSequenceEqual(expectedArray2122, first[12]);
            Assert.IsEmpty(first[13]);
            Assert.IsNull(first[14]);
            first[12].Clear();

            Assert.AreSequenceEqual(expectedArray2122, second[12]);
            Assert.AreSequenceEqual(expectedArray2122, saved.NeedAttachEntries[0].Value);
            Dictionary<int, List<int>> transfers = new Dictionary<int, List<int>>();
            await transfers.RestoreListDictionary(SaveStateMap.ThawCollections(saved.NeedStationTransferEntries)).ConfigureAwait(false);
            Assert.AreSequenceEqual(expectedArray2122, transfers[12]);
        }

        [TestMethod]
        public async Task RoutePathSnapshotsOwnWaitingPointsAndLoopEnds()
        {
            TrackCircuitRoutePath source = new TrackCircuitRoutePath();
            source.WaitingPoints.Add(new WaitingPointDetail { WaitTime = 30 });
            source.LoopEnd.Add(7);

            TrackCircuitRoutePathSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            source.WaitingPoints[0].WaitTime = 40;
            source.LoopEnd[0] = 8;
            TrackCircuitRoutePath restored = new TrackCircuitRoutePath();
            await restored.Restore(snapshot).ConfigureAwait(false);

            Assert.AreEqual(30, restored.WaitingPoints[0].WaitTime);
            Assert.AreEqual(7, restored.LoopEnd[0]);
            restored.WaitingPoints[0].WaitTime = 50;
            restored.LoopEnd[0] = 9;
            TrackCircuitRoutePath restoredAgain = new TrackCircuitRoutePath();
            await restoredAgain.Restore(snapshot).ConfigureAwait(false);
            Assert.AreEqual(30, restoredAgain.WaitingPoints[0].WaitTime);
            Assert.AreEqual(7, restoredAgain.LoopEnd[0]);
        }

        [TestMethod]
        public async Task TrackCircuitSnapshotOwnsDeadlockCollectionsAtCapture()
        {
            TrackCircuitSection source = new TrackCircuitSection(1);
            source.DeadlockTraps.Add(2, [3]);
            source.DeadlockActives.Add(4);
            source.DeadlockAwaited.Add(5);

            TrackCircuitSectionSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            source.DeadlockTraps[2].Clear();
            source.DeadlockActives.Clear();
            source.DeadlockAwaited.Clear();

            Assert.AreSequenceEqual(expectedArray3, snapshot.DeadlockTraps[2]);
            Assert.AreSequenceEqual(expectedArray4, snapshot.DeadlocksActive);
            Assert.AreSequenceEqual(expectedArray5, snapshot.DeadlocksAwaited);
        }

        [TestMethod]
        public async Task TrackCircuitSnapshotPreservesActivePinSlotsAndEmptySentinel()
        {
            TrackCircuitSection source = new TrackCircuitSection(1);
            TrackPin linkedPin = new TrackPin(17, TrackDirection.Reverse);
            TrackPin clearedPin = linkedPin.FromLink(-1);
            source.ActivePins[TrackDirection.Ahead, SignalLocation.FarEnd] = linkedPin;
            source.ActivePins[TrackDirection.Reverse, SignalLocation.FarEnd] = clearedPin;

            TrackCircuitSectionSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            TrackCircuitPinSaveState savedPin = snapshot.ActivePins[(int)TrackDirection.Ahead, (int)SignalLocation.FarEnd];
            Assert.AreEqual(17, savedPin.Link);
            Assert.AreEqual(TrackDirection.Reverse, savedPin.Direction);
            TrackCircuitPinSaveState emptyPin = snapshot.ActivePins[(int)TrackDirection.Reverse, (int)SignalLocation.NearEnd];
            Assert.AreEqual(-1, emptyPin.Link);
            Assert.AreEqual((TrackDirection)(-1), emptyPin.Direction);
            source.ActivePins[TrackDirection.Ahead, SignalLocation.FarEnd] = TrackPin.Empty;

            TrackCircuitSection restored = new TrackCircuitSection(1);
            await restored.Restore(snapshot).ConfigureAwait(false);

            Assert.AreEqual(linkedPin, restored.ActivePins[TrackDirection.Ahead, SignalLocation.FarEnd]);
            Assert.AreEqual(TrackPin.Empty, restored.ActivePins[TrackDirection.Reverse, SignalLocation.NearEnd]);
            Assert.AreEqual(clearedPin, restored.ActivePins[TrackDirection.Reverse, SignalLocation.FarEnd]);
        }

        [TestMethod]
        public async Task TrackCircuitRestoresDoNotShareDeadlockCollections()
        {
            TrackCircuitSection source = new TrackCircuitSection(1)
            {
                DeadlockBoundaries = new Dictionary<int, int> { [6] = 7 },
            };
            source.DeadlockTraps.Add(2, [3]);
            TrackCircuitSectionSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            TrackCircuitSection first = new TrackCircuitSection(1);
            TrackCircuitSection second = new TrackCircuitSection(1);

            await first.Restore(snapshot).ConfigureAwait(false);
            await second.Restore(snapshot).ConfigureAwait(false);
            first.DeadlockTraps[2].Clear();
            first.DeadlockTraps.Add(8, [9]);
            first.DeadlockBoundaries[6] = 10;

            Assert.AreSequenceEqual(expectedArray3, second.DeadlockTraps[2]);
            Assert.AreSequenceEqual(expectedArray3, snapshot.DeadlockTraps[2]);
            Assert.HasCount(1, second.DeadlockTraps);
            Assert.HasCount(1, snapshot.DeadlockTraps);
            Assert.AreEqual(7, second.DeadlockBoundaries[6]);
            Assert.AreEqual(7, snapshot.DeadlockBoundaries[6]);
        }

        [TestMethod]
        public void TrainDeadlockSnapshotsAndRestoresOwnNestedDictionaries()
        {
            TrainDeadlockInfo source = new TrainDeadlockInfo(null);
            source.SetDeadlockInfo(1, 2, 3);
            Dictionary<int, List<Dictionary<int, int>>> snapshot = source.Snapshot();
            Assert.IsTrue(source.TryGet(1, out List<Dictionary<int, int>> live));
            live[0][3] = 4;
            source.SetDeadlockInfo(1, 5, 6);

            TrainDeadlockInfo first = new TrainDeadlockInfo(null, snapshot);
            TrainDeadlockInfo second = new TrainDeadlockInfo(null, snapshot);
            Assert.IsTrue(first.TryGet(1, out List<Dictionary<int, int>> firstEntries));
            Assert.AreEqual(2, firstEntries[0][3]);
            Assert.HasCount(1, firstEntries);
            firstEntries[0][3] = 7;
            firstEntries.Clear();

            Assert.IsTrue(second.TryGet(1, out List<Dictionary<int, int>> secondEntries));
            Assert.AreEqual(2, secondEntries[0][3]);
            Assert.HasCount(1, snapshot[1]);
            Assert.AreEqual(2, snapshot[1][0][3]);
        }

        [TestMethod]
        public async Task SignalSnapshotsOwnNextSignalsAndTrainLocks()
        {
            if (SignalTypeRegistry.Instance == null)
                SignalTypeRegistry.Restore(new SignalConfigurationModel());
            Signal source = new Signal(1, SignalCategory.Signal, default);
            source.Signalfound[0] = 2;
            _ = source.LockForTrain(3, 4);

            SignalSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            source.Signalfound[0] = 5;
            Assert.IsTrue(source.UnlockForTrain(3, 4));

            Assert.AreEqual(2, snapshot.NextActiveSignals[0]);
            Assert.AreSequenceEqual(new[] { (3, 4) }, snapshot.LockedTrains);
        }

        [TestMethod]
        public async Task SignallingDeadlockSnapshotsAndRestoresOwnPathIndexes()
        {
            DeadlockInfo source = new DeadlockInfo();
            source.PathReferences.Add(1, [2]);
            source.TrainLengthFit.Add(3, new Dictionary<int, bool> { [2] = true });
            source.TrainOwnPath.Add(3, 2);
            DeadlockInfoSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            source.PathReferences[1].Clear();
            source.TrainLengthFit[3][2] = false;

            DeadlockInfo first = new DeadlockInfo();
            DeadlockInfo second = new DeadlockInfo();
            await first.Restore(snapshot).ConfigureAwait(false);
            await second.Restore(snapshot).ConfigureAwait(false);
            Assert.AreSequenceEqual(expectedArray2, first.PathReferences[1]);
            Assert.IsTrue(first.TrainLengthFit[3][2]);
            first.PathReferences[1].Clear();
            first.TrainLengthFit[3][2] = false;
            first.TrainOwnPath.Clear();

            Assert.AreSequenceEqual(expectedArray2, second.PathReferences[1]);
            Assert.IsTrue(second.TrainLengthFit[3][2]);
            Assert.AreEqual(2, second.TrainOwnPath[3]);
            Assert.AreEqual(2, snapshot.TrainOwnPath[3]);
        }

        [TestMethod]
        public async Task StationStopSnapshotsOwnWaitingConnections()
        {
            StationStop source = new StationStop();
            source.EnsureListsExists();
            source.ConnectionsWaiting.Add(2);

            StationStopSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
            source.ConnectionsWaiting.Clear();

            Assert.AreSequenceEqual(expectedArray2, snapshot.ConnectionsWaiting);
        }
    }
}