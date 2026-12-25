using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public sealed class SignallingSnapshotWireTests
    {
        [TestMethod]
        public void SectionRetainsRectangularPinsAndDictionaryOrder()
        {
#pragma warning disable CA1814 // Exercise the original rectangular pin encoding.
            TrackCircuitPinSaveState[,] pins = new TrackCircuitPinSaveState[2, 3];
#pragma warning restore CA1814
            pins[0, 2] = new TrackCircuitPinSaveState { Link = 29, Direction = TrackDirection.Reverse };
            pins[1, 0] = new TrackCircuitPinSaveState { Link = -1, Direction = (TrackDirection)(-1) };
            LegacyCircuitSection legacy = new LegacyCircuitSection
            {
                Index = 8,
                ActivePins = pins,
                TrackCircuitState = new LegacyCircuitState
                {
                    OccupationStates = [new(27, Direction.Backward), new(2, Direction.Forward)],
                    TrainReservation = new TrainReservationItemSaveState(31, Direction.Forward),
                    TrainPreReserved = [new(19, Direction.Backward), new(3, Direction.Forward)],
                    TrainClaimed = [],
                },
                DeadlockTraps = new Dictionary<int, List<int>> { [23] = [7, 2], [3] = [], [12] = null },
                DeadlocksActive = [],
                DeadlockBoundaries = new Dictionary<int, int> { [19] = 42, [1] = 16 },
            };

            byte[] bytes = MemoryPackSerializer.Serialize(legacy);
            TrackCircuitSectionSaveState snapshot = MemoryPackSerializer.Deserialize<TrackCircuitSectionSaveState>(bytes);
            Assert.AreEqual(2, snapshot.ActivePins.DirectionCount);
            Assert.AreEqual(3, snapshot.ActivePins.LocationCount);
            Assert.AreEqual(29, snapshot.ActivePins[0, 2].Link);
            Assert.AreEqual((TrackDirection)(-1), snapshot.ActivePins[1, 0].Direction);
            Assert.AreSequenceEqual(legacy.TrackCircuitState.OccupationStates, snapshot.TrackCircuitState.OccupationStates);
            Assert.AreSequenceEqual(legacy.TrackCircuitState.TrainPreReserved, snapshot.TrackCircuitState.TrainPreReserved);
            Assert.AreEqual(31, snapshot.TrackCircuitState.TrainReservation.Value.TrainNumber);
            Assert.AreSequenceEqual(legacy.DeadlockTraps.Keys, snapshot.DeadlockTraps.Keys);
            Assert.AreSequenceEqual(legacy.DeadlockBoundaries.Keys, snapshot.DeadlockBoundaries.Keys);
            Assert.AreSequenceEqual(legacy.DeadlockTraps[23], snapshot.DeadlockTraps[23]);
            Assert.IsTrue(snapshot.DeadlockTraps[3].IsEmpty);
            Assert.IsTrue(snapshot.DeadlockTraps[12].IsDefault);
            Assert.IsTrue(snapshot.DeadlocksActive.IsEmpty);
            Assert.IsTrue(snapshot.DeadlocksAwaited.IsDefault);
            SnapshotAssert.AreEquivalent(legacy, MemoryPackSerializer.Deserialize<LegacyCircuitSection>(MemoryPackSerializer.Serialize(snapshot)));

            TrackCircuitPinMatrix ownedPins = new TrackCircuitPinMatrix(pins);
            pins[0, 2] = default;
            Assert.AreEqual(29, ownedPins[0, 2].Link);
        }

        [TestMethod]
        public void RouteRetainsNestedSequenceOrderAndAbsentRows()
        {
            LegacyRoutePath legacy = new LegacyRoutePath
            {
                RoutePaths = [new LegacyPartialPath { RouteElements = [new LegacyRouteElement { TrackCircuitSectionIndex = 42, OutPin = [TrackDirection.Reverse, TrackDirection.Ahead] }] }, null],
                Waitpoints = [[7, 3, 19], null, []],
                LoopEnd = [13, 2, 13],
                ReversalInfoSaveStates = [new TrackCircuitReversalInfoSaveState { ReversalIndex = 17 }, null],
            };

            byte[] bytes = MemoryPackSerializer.Serialize(legacy);
            TrackCircuitRoutePathSaveState snapshot = MemoryPackSerializer.Deserialize<TrackCircuitRoutePathSaveState>(bytes);
            Assert.IsTrue(snapshot.AlternativePaths.IsDefault);
            Assert.AreEqual(42, snapshot.RoutePaths[0].RouteElements[0].TrackCircuitSectionIndex);
            Assert.AreSequenceEqual(legacy.RoutePaths[0].RouteElements[0].OutPin, snapshot.RoutePaths[0].RouteElements[0].OutPin);
            Assert.IsNull(snapshot.RoutePaths[1]);
            Assert.AreSequenceEqual(legacy.Waitpoints[0], snapshot.Waitpoints[0]);
            Assert.IsTrue(snapshot.Waitpoints[1].IsDefault);
            Assert.IsTrue(snapshot.Waitpoints[2].IsEmpty);
            Assert.AreSequenceEqual(legacy.LoopEnd, snapshot.LoopEnd);
            SnapshotAssert.AreEquivalent(legacy, MemoryPackSerializer.Deserialize<LegacyRoutePath>(MemoryPackSerializer.Serialize(snapshot)));
        }

        [TestMethod]
        public void SignalRetainsOrderedLocksAndAbsentJunctions()
        {
            LegacySignal legacy = new LegacySignal
            {
                SignalIndex = 16,
                NextActiveSignals = [31, -1, 4],
                LockedTrains = [(29, 1), (2, 0)],
            };

            byte[] bytes = MemoryPackSerializer.Serialize(legacy);
            SignalSaveState snapshot = MemoryPackSerializer.Deserialize<SignalSaveState>(bytes);
            Assert.AreEqual(16, snapshot.SignalIndex);
            Assert.AreSequenceEqual(legacy.NextActiveSignals, snapshot.NextActiveSignals);
            Assert.AreSequenceEqual(legacy.LockedTrains, snapshot.LockedTrains);
            Assert.IsTrue(snapshot.JunctionsPassed.IsDefault);
            SnapshotAssert.AreEquivalent(legacy, MemoryPackSerializer.Deserialize<LegacySignal>(MemoryPackSerializer.Serialize(snapshot)));
        }

        [TestMethod]
        public void DeadlockRetainsNestedDictionaryOrderAndAbsentValues()
        {
            LegacyDeadlock legacy = new LegacyDeadlock
            {
                AvailablePaths = [],
                TrainLengthFit = new Dictionary<int, Dictionary<int, bool>>
                {
                    [99] = new Dictionary<int, bool> { [8] = true, [1] = false },
                    [12] = null,
                    [33] = [],
                },
            };

            byte[] bytes = MemoryPackSerializer.Serialize(legacy);
            DeadlockInfoSaveState snapshot = MemoryPackSerializer.Deserialize<DeadlockInfoSaveState>(bytes);
            Assert.AreSequenceEqual(legacy.TrainLengthFit.Keys, snapshot.TrainLengthFit.Keys);
            Assert.AreSequenceEqual(legacy.TrainLengthFit[99].Keys, snapshot.TrainLengthFit[99].Keys);
            Assert.IsTrue(snapshot.TrainLengthFit[99][8]);
            Assert.IsNull(snapshot.TrainLengthFit[12]);
            Assert.IsEmpty(snapshot.TrainLengthFit[33]);
            Assert.IsNull(snapshot.PathReferences);
            SnapshotAssert.AreEquivalent(legacy, MemoryPackSerializer.Deserialize<LegacyDeadlock>(MemoryPackSerializer.Serialize(snapshot)));
        }
    }

    // Pre-migration types supply the reference bytes; member names do not affect the sequential layout.
#pragma warning disable CA1819, CA2227 // Deliberately mirror mutable wire contracts.
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacyCircuitSection
    {
        public int Index { get; init; }
#pragma warning disable CA1814 // The reference model must retain the original wire type.
        public TrackCircuitPinSaveState[,] ActivePins { get; init; }
#pragma warning restore CA1814
        public int JunctionSetManual { get; init; }
        public int JunctionLastRoute { get; init; }
        public LegacyCircuitState TrackCircuitState { get; init; }
        public Dictionary<int, List<int>> DeadlockTraps { get; init; }
        public Collection<int> DeadlocksActive { get; init; }
        public Collection<int> DeadlocksAwaited { get; init; }
        public int DeadlockReference { get; init; }
        public Dictionary<int, int> DeadlockBoundaries { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacyRoutePath
    {
        public int ActivePath { get; init; }
        public int ActiveAlternativePath { get; init; }
        public Collection<LegacyPartialPath> RoutePaths { get; init; }
        public Collection<LegacyPartialPath> AlternativePaths { get; init; }
        public Collection<int[]> Waitpoints { get; init; }
        public Collection<int> LoopEnd { get; init; }
        public int OriginalSubPath { get; init; }
        public Collection<TrackCircuitReversalInfoSaveState> ReversalInfoSaveStates { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacyDeadlock
    {
        public int DeadlockIndex { get; init; }
        public Collection<DeadlockPathInfoSaveState> AvailablePaths { get; init; }
        public Dictionary<int, List<int>> PathReferences { get; init; }
        public Dictionary<int, List<int>> TrainReferences { get; init; }
        public Dictionary<int, Dictionary<int, bool>> TrainLengthFit { get; init; }
        public Dictionary<int, int> TrainOwnPath { get; init; }
        public Dictionary<int, int> InverseInfo { get; init; }
        public Dictionary<int, Dictionary<int, int>> TrainSubpathIndex { get; init; }
        public int NextTrainSubpathIndex { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacyCircuitState
    {
        public Collection<TrainReservationItemSaveState> OccupationStates { get; init; }
        public TrainReservationItemSaveState? TrainReservation { get; init; }
        public int SignalReserved { get; init; }
        public Collection<TrainReservationItemSaveState> TrainPreReserved { get; init; }
        public Collection<TrainReservationItemSaveState> TrainClaimed { get; init; }
        public bool Forced { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacyPartialPath
    {
        public Collection<LegacyRouteElement> RouteElements { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacyRouteElement
    {
        public int TrackCircuitSectionIndex { get; init; }
        public TrackDirection Direction { get; init; }
        public TrackDirection[] OutPin { get; init; }
        public TrackCircuitRouteElementAlternativePathSaveState AlternativePathStart { get; init; }
        public TrackCircuitRouteElementAlternativePathSaveState AlternativePathEnd { get; init; }
        public bool FacingPoint { get; init; }
        public int AlternativePathIndex { get; init; }
        public int MovingTableApproachPath { get; init; }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class LegacySignal
    {
        public int SignalIndex { get; init; }
        public LegacyPartialPath SignalRoute { get; init; }
        public int EnabledTrainNumber { get; init; }
        public Collection<int> NextActiveSignals { get; init; }
        public int TrainRouteIndex { get; init; }
        public SignalHoldState HoldState { get; init; }
        public Collection<int> JunctionsPassed { get; init; }
        public bool FullRoute { get; init; }
        public bool AllowPartialRoute { get; init; }
        public bool PropagatedAhead { get; init; }
        public bool PropagatedPreviously { get; init; }
        public bool ForcePropagationOnApproachControl { get; init; }
        public int SignalNumClearAheadActive { get; init; }
        public int RequestedNumClearAhead { get; init; }
        public bool ApproachControlCleared { get; init; }
        public bool ApproachControlSet { get; init; }
        public bool ClaimLocked { get; init; }
        public SignalPermission OverridePermission { get; init; }
        public Collection<(int, int)> LockedTrains { get; init; }
    }
#pragma warning restore CA1819, CA2227
}