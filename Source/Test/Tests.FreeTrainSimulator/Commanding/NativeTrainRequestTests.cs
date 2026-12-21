using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Signalling;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.Signalling;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private const byte CurrentJournalBaselineMemberCount = 22;

        [TestMethod]
        public async Task RejectedTrainRequestBindingsPreserveReplayAndNativeFeedbackAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RejectedTrainRequestBindingsPreserveReplayAndNativeFeedbackAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateTrainRequestViewer(simulator);
            Train train = viewer.PlayerTrain;
            SetRequestControlMode(train, TrainControlMode.Explorer);
            IReplayEntry suffix = BeginQueuedReplay(simulator);
            int recorded = simulator.Log.ReplayHistory.Count;
            string message = null;
            simulator.Confirmer.DisplayMessage += (_, args) => message = args.Text;

            TriggerKey(viewer, UserCommand.GameSwitchManualMode, KeyEventType.KeyPressed);
            Assert.Contains(Simulation.Catalog.GetString("Cannot change to Manual Mode while in Explorer Mode"), message);
            Assert.AreEqual(TrainControlMode.Explorer, train.ControlMode);

            SetRequestControlMode(train, TrainControlMode.AutoNode);
            TriggerKey(viewer, UserCommand.GameResetSignalForward, KeyEventType.KeyPressed);
            TriggerKey(viewer, UserCommand.GameResetSignalBackward, KeyEventType.KeyPressed);
            TriggerKey(viewer, UserCommand.GameResetOutOfControlMode, KeyEventType.KeyPressed);
            TriggerKey(viewer, UserCommand.GameClearSignalBackward, KeyEventType.KeyPressed);
            Assert.Contains(Simulation.Catalog.GetString("Cannot clear signal behind train while in AUTO mode"), message);
            Assert.AreEqual(TrainEvent.PermissionDenied, simulator.SoundNotify);
            Assert.AreEqual(TrainControlMode.AutoNode, train.ControlMode);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            Assert.HasCount(1, simulator.PendingReplayEntries);
            Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
            Assert.HasCount(recorded, simulator.Log.ReplayHistory);
        }

        [TestMethod]
        public async Task AcceptedManualRequestNotifiesBeforeChangingModeAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AcceptedManualRequestNotifiesBeforeChangingModeAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Train train = simulator.PlayerLocomotive.Train;
            SetRequestControlMode(train, TrainControlMode.AutoNode);
            BeginQueuedReplay(simulator);
            int accepted = 0;
            train.RequestToggleManualMode(() =>
            {
                Assert.AreEqual(TrainControlMode.AutoNode, train.ControlMode);
                Assert.IsTrue(simulator.Log.ReplayOwnsInput);
                simulator.Log.TakeOverReplay();
                accepted++;
            });

            Assert.AreEqual(1, accepted);
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.AreEqual(TrainControlMode.Manual, train.ControlMode);
        }

        [TestMethod]
        public async Task AcceptedManualKeyTakesOverButNativeRequestDoesNotAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AcceptedManualKeyTakesOverButNativeRequestDoesNotAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateTrainRequestViewer(simulator);
            Train train = viewer.PlayerTrain;
            SetRequestControlMode(train, TrainControlMode.AutoNode);
            IReplayEntry suffix = BeginQueuedReplay(simulator);
            train.RequestToggleManualMode();
            Assert.AreEqual(TrainControlMode.Manual, train.ControlMode);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);

            SetRequestControlMode(train, TrainControlMode.AutoNode);
            TriggerKey(viewer, UserCommand.GameSwitchManualMode, KeyEventType.KeyPressed);
            Assert.AreEqual(TrainControlMode.Manual, train.ControlMode);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.IsEmpty(simulator.PendingReplayEntries);
        }

        [TestMethod]
        [DataRow(false, Direction.Forward)]
        [DataRow(true, Direction.Forward)]
        [DataRow(false, Direction.Backward)]
        [DataRow(true, Direction.Backward)]
        public async Task ExploreSignalKeysTargetSignalLoadedFromRouteAsync(bool reset, Direction direction)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreSignalKeysTargetSignalLoadedFromRouteAsync), [reset, direction], TestContext).ConfigureAwait(false))
                return;

            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            Simulation simulator = await StartSignalExploreAsync(fixture, reset, direction).ConfigureAwait(false);

            Assert.HasCount(1, simulator.SignalEnvironment.Signals);
            Signal signal = simulator.SignalEnvironment.Signals[0];
            Assert.HasCount(1, signal.SignalHeads);
            Assert.AreEqual(0, signal.SignalHeads[0].TDBIndex);
            Assert.AreEqual(reset ? SignalAspectState.Clear1 : SignalAspectState.Stop, signal.SignalLR(SignalFunctionType.Normal));
            Assert.AreEqual(SignalPermission.Denied, signal.OverridePermission);

            Viewer viewer = CreateTrainRequestViewer(simulator);
            TrackCircuitPartialPathRoute route = viewer.PlayerTrain.ValidRoutes[direction];
            int resetBoundary = route.GetRouteIndex(signal.TrackCircuitNextIndex, 0);
            if (reset)
            {
                Assert.IsGreaterThan(0, resetBoundary);
                Assert.IsNotNull(signal.EnabledTrain);
                Assert.AreSame(viewer.PlayerTrain, signal.EnabledTrain.Train);
                Assert.AreEqual(direction, signal.EnabledTrain.Direction);
            }
            BeginQueuedReplay(simulator);
            UserCommand command = direction == Direction.Forward
                ? (reset ? UserCommand.GameResetSignalForward : UserCommand.GameClearSignalForward)
                : (reset ? UserCommand.GameResetSignalBackward : UserCommand.GameClearSignalBackward);
            TriggerKey(viewer, command, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            if (reset)
            {
                Assert.AreSame(route, viewer.PlayerTrain.ValidRoutes[direction]);
                Assert.HasCount(resetBoundary, route);
                Assert.IsNull(signal.EnabledTrain);
            }
            else
            {
                Assert.AreNotSame(route, viewer.PlayerTrain.ValidRoutes[direction]);
                Assert.AreEqual(SignalAspectState.Stop, signal.SignalLR(SignalFunctionType.Normal));
            }
        }

        [TestMethod]
        [DataRow(false, Direction.Forward, false)]
        [DataRow(false, Direction.Backward, false)]
        [DataRow(true, Direction.Forward, false)]
        [DataRow(true, Direction.Backward, false)]
        [DataRow(false, Direction.Forward, true)]
        [DataRow(false, Direction.Backward, true)]
        public async Task ExploreSignalRequestReplaysToExactMarkerAsync(bool reset, Direction direction, bool propagates)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreSignalRequestReplaysToExactMarkerAsync), [reset, direction, propagates], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-signal-replay-");
            CommandJournalRecording recording = null;
            try
            {
                SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, directory.FullName);
                Simulation live = await fixture.CreateSimulatorWithSignals(reset || propagates, direction, reset || propagates, 0, propagates, TestContext.CancellationToken).ConfigureAwait(false);
                await StartSignalExploreAsync(live, fixture, propagates).ConfigureAwait(false);
                if (reset)
                {
                    Signal propagated = live.SignalEnvironment.Signals.Single(signal => signal.SignalHeads[0].TDBIndex == 1);
                    Assert.AreSame(live.OriginalPlayerTrain, propagated.EnabledTrain?.Train);
                    Assert.AreEqual(direction, propagated.EnabledTrain.Direction);
                }
                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "signal-request");
                (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "signal-checkpoint");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), TestContext.CancellationToken).ConfigureAwait(false);
                live.Update(0.05);
                Viewer viewer = CreateTrainRequestViewer(live);
                if (propagates)
                {
                    TriggerKey(viewer, direction == Direction.Forward ? UserCommand.GameResetSignalForward : UserCommand.GameResetSignalBackward, KeyEventType.KeyPressed);
                    Assert.IsTrue(live.SignalEnvironment.Signals.All(signal => signal.EnabledTrain == null));
                }
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, TestContext.CancellationToken).ConfigureAwait(false);
                Guid before = Guid.NewGuid();
                Guid after = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(before));
                string initial = Observe(live);
                UserCommand key = direction == Direction.Forward
                    ? (reset ? UserCommand.GameResetSignalForward : UserCommand.GameClearSignalForward)
                    : (reset ? UserCommand.GameResetSignalBackward : UserCommand.GameClearSignalBackward);
                TriggerKey(viewer, key, KeyEventType.KeyPressed);
                Assert.IsFalse(recording.RecordingFailed, "The native accepted request should remain journaled.");
                string applied = Observe(live);
                if (reset)
                    Assert.IsTrue(live.SignalEnvironment.Signals.All(signal => signal.EnabledTrain == null));
                if (propagates)
                {
                    Signal downstream = live.SignalEnvironment.Signals.Single(signal => signal.SignalHeads[0].TDBIndex == 1);
                    Assert.AreSame(live.OriginalPlayerTrain, downstream.EnabledTrain?.Train);
                    Assert.AreEqual(direction, downstream.EnabledTrain.Direction);
                }
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(after));
                live.Update(0.05);
                Guid later = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(later));
                string advanced = Observe(live);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertMarkerAsync(before, initial, 2).ConfigureAwait(false);
                await AssertMarkerAsync(after, applied, 1).ConfigureAwait(false);
                await AssertMarkerAsync(after, applied, 2).ConfigureAwait(false);
                await AssertMarkerAsync(later, advanced, 1).ConfigureAwait(false);
                await AssertMarkerAsync(later, advanced, 2).ConfigureAwait(false);

                Simulation mismatched = await ReplayAsync(after, 2).ConfigureAwait(false);
                Signal target = mismatched.SignalEnvironment.Signals.Single(signal => signal.SignalHeads[0].TDBIndex == (propagates ? 1 : 0));
                target.OverridePermission = target.OverridePermission == SignalPermission.Granted ? SignalPermission.Denied : SignalPermission.Granted;
                string changed = Observe(mismatched);
                InvalidDataException authority = await Assert.ThrowsExactlyAsync<InvalidDataException>(async() => await CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, TestContext.CancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.Contains("target, route, or authority", authority.Message);
                Assert.AreEqual(changed, Observe(mismatched), "The native mutation must not run when the recorded authority differs.");

                // Same track items, circuit count and IDs, but move one head within its vector.
                _ = await fixture.CreateSimulatorWithSignals(reset || propagates, direction, reset || propagates, 1, propagates, TestContext.CancellationToken).ConfigureAwait(false);
                InvalidDataException topology = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ReplayAsync(after, 2)).ConfigureAwait(false);
                Assert.Contains("route signal topology has changed", topology.Message);

                string Observe(Simulation simulator)
                {
                    Train train = simulator.OriginalPlayerTrain;
                    string route = string.Join(",", train.ValidRoutes[direction].Select(element => $"{element.TrackCircuitSection.Index}:{element.Direction}"));
                    string signals = string.Join(",", simulator.SignalEnvironment.Signals.Select(signal =>
                        $"{signal.SignalLR(SignalFunctionType.Normal)}:{signal.OverridePermission}:{signal.EnabledTrain?.Train.Number}:{signal.EnabledTrain?.Direction}"));
                    return $"{route};{signals}";
                }

                Task<Simulation> ReplayAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync([pair, successor], marker, null, segment,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), TestContext.CancellationToken);

                async Task AssertMarkerAsync(Guid marker, string state, int segment)
                {
                    Simulation replay = await ReplayAsync(marker, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(state, Observe(replay));
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(Direction.Forward)]
        [DataRow(Direction.Backward)]
        public async Task ExploreSignalClearAheadSurvivesExactJournalBaselineAsync(Direction direction)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreSignalClearAheadSurvivesExactJournalBaselineAsync), [direction], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-signal-baseline-");
            CommandJournalRecording recording = null;
            try
            {
                SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, directory.FullName);
                Simulation live = await StartSignalExploreAsync(fixture, true, direction).ConfigureAwait(false);
                Signal signal = live.SignalEnvironment.Signals[0];
                Assert.AreEqual(3, signal.GetRequestNumberClearAheadExplorer(false, 0));

                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "signal");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), TestContext.CancellationToken).ConfigureAwait(false);
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Train liveTrain = live.OriginalPlayerTrain;
                (int Circuit, TrackDirection Direction)[] forward = ObserveRoute(liveTrain, Direction.Forward);
                (int Circuit, TrackDirection Direction)[] backward = ObserveRoute(liveTrain, Direction.Backward);
                int frontCursor = liveTrain.PresentPosition[Direction.Forward].RouteListIndex;
                int rearCursor = liveTrain.PresentPosition[Direction.Backward].RouteListIndex;
                Assert.AreEqual(direction, signal.EnabledTrain.Direction);
                int trackItem = signal.SignalHeads[0].TDBIndex;
                bool liveReset = false;
                liveTrain.RequestResetSignal(direction, () => liveReset = true);
                Assert.IsTrue(liveReset);
                (int Circuit, TrackDirection Direction)[] resetRoute = ObserveRoute(liveTrain, direction);
                SignalPermission resetPermission = signal.OverridePermission;
                SignalAspectState resetAspect = signal.SignalLR(SignalFunctionType.Normal);

                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), TestContext.CancellationToken).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, TestContext.CancellationToken).ConfigureAwait(false);
                Signal restored = replay.SignalEnvironment.Signals[0];
                Train restoredTrain = replay.OriginalPlayerTrain;
                Assert.AreEqual(trackItem, restored.SignalHeads[0].TDBIndex);
                Assert.AreEqual(3, restored.GetRequestNumberClearAheadExplorer(false, 0));
                Assert.AreSequenceEqual(forward, ObserveRoute(restoredTrain, Direction.Forward));
                Assert.AreSequenceEqual(backward, ObserveRoute(restoredTrain, Direction.Backward));
                Assert.AreEqual(frontCursor, restoredTrain.PresentPosition[Direction.Forward].RouteListIndex);
                Assert.AreEqual(rearCursor, restoredTrain.PresentPosition[Direction.Backward].RouteListIndex);
                Assert.IsNotNull(restored.EnabledTrain);
                Assert.AreSame(restoredTrain, restored.EnabledTrain.Train);
                Assert.AreEqual(direction, restored.EnabledTrain.Direction);

                bool restoredReset = false;
                restoredTrain.RequestResetSignal(direction, () => restoredReset = true);
                Assert.IsTrue(restoredReset);
                Assert.AreSequenceEqual(resetRoute, ObserveRoute(restoredTrain, direction));
                Assert.IsNull(restored.EnabledTrain);
                Assert.AreEqual(resetPermission, restored.OverridePermission);
                Assert.AreEqual(resetAspect, restored.SignalLR(SignalFunctionType.Normal));

                static (int Circuit, TrackDirection Direction)[] ObserveRoute(Train train, Direction direction) => train.ValidRoutes[direction].Select(element => (element.TrackCircuitSection.Index, element.Direction)).ToArray();
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task ExactJournalBaselinePreservesDirectionalCircuitOccupationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExactJournalBaselinePreservesDirectionalCircuitOccupationAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-occupation-baseline-");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartSignalExploreAsync(new SyntheticPathFixture(TestContext, directory.FullName), true, Direction.Forward).ConfigureAwait(false);
                Assert.IsTrue(live.PlayerLocomotive.TryHandleRecordedReverserKey(true, static () => { }));
                live.PlayerLocomotive.SetTrainBrakeValue(0);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                Train train = live.OriginalPlayerTrain;
                for (int tick = 0; tick < 80 && train.SpeedMpS <= 0.5f; tick++)
                    live.Update(0.125);
                Assert.IsGreaterThan(0.5f, train.SpeedMpS);

                // Exercise SetOccupied's direction fallback for a backward-routed train outside its route.
                TrackCircuitSection section = TrackCircuitSection.TrackCircuitList.First(candidate => candidate.Index > 0
                    && candidate.CircuitType == TrackCircuitType.Normal && !candidate.CircuitState.Occupied()
                    && train.ValidRoutes[Direction.Backward].GetRouteIndex(candidate.Index, 0) < 0);
                int sectionIndex = section.Index;
                section.SetOccupied(new Train.TrainRouted(train, Direction.Backward));
                Assert.IsTrue(section.CircuitState.Occupied(Direction.Forward, false));
                Assert.IsFalse(section.CircuitState.Occupied(Direction.Backward, false));
                PropertyInfo occupationProperty = typeof(TrackCircuitState).GetProperty("OccupationState", BindingFlags.Instance | BindingFlags.NonPublic);
                ImmutableArray<ImmutableArray<Direction>> occupationShape = TrackCircuitSection.TrackCircuitList.Select(circuit =>
                    ((IReadOnlyDictionary<Train.TrainRouted, Direction>)occupationProperty.GetValue(circuit.CircuitState)).Values.ToImmutableArray()).ToImmutableArray();

                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "occupation");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), TestContext.CancellationToken).ConfigureAwait(false);
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertOccupationAsync(pair.BaselinePath, Direction.Forward).ConfigureAwait(false);

                int headerLength;
                using (FileStream stream = File.OpenRead(pair.BaselinePath))
                {
                    await RecoveryBaselineHeaderCodec.SkipAsync(stream, TestContext.CancellationToken).ConfigureAwait(false);
                    headerLength = checked((int)stream.Position);
                }
                byte[] current = await File.ReadAllBytesAsync(pair.BaselinePath, TestContext.CancellationToken).ConfigureAwait(false);
                int occupationOffset = headerLength + current.AsSpan(headerLength).LastIndexOf(MemoryPackSerializer.Serialize(occupationShape));
                Assert.IsGreaterThan(headerLength, occupationOffset);
                Assert.AreEqual(CurrentJournalBaselineMemberCount, current[headerLength]);
                int weatherAndLaterBytes = ExploreWeatherAndLaterBaselineMemberSize(live);
                byte[] preWeather = current.AsSpan(0, current.Length - weatherAndLaterBytes).ToArray();
                preWeather[headerLength] = 19;
                string preWeatherPath = await WriteBaselineAsync("pre-weather", preWeather).ConfigureAwait(false);
                await AssertOccupationAsync(preWeatherPath, Direction.Forward).ConfigureAwait(false);

                int trailingStateBytes = 2 * MemoryPackSerializer.Serialize<float?>(0f).Length
                    + MemoryPackSerializer.Serialize<TractionCutOffRelayState?>(null).Length + MemoryPackSerializer.Serialize<double?>(null).Length + 1
                    + MemoryPackSerializer.Serialize(default(ImmutableArray<byte>)).Length + weatherAndLaterBytes;
                byte[] previous = current.AsSpan(0, current.Length - trailingStateBytes).ToArray();
                previous[headerLength] = 13;
                await AssertOccupationAsync(await WriteBaselineAsync("previous", previous).ConfigureAwait(false), Direction.Forward).ConfigureAwait(false);
                byte[] prior = new byte[occupationOffset + SHA256.HashSizeInBytes];
                current.AsSpan(0, occupationOffset).CopyTo(prior);
                prior[headerLength] = 11;
                string priorPath = await WriteBaselineAsync("prior", prior).ConfigureAwait(false);
                await AssertOccupationAsync(priorPath, Direction.Backward).ConfigureAwait(false);

                await AssertMalformedAsync("outer-count", [], "saved track circuits").ConfigureAwait(false);
                await AssertMalformedAsync("row-count", occupationShape.SetItem(sectionIndex, []), "saved circuit occupation rows").ConfigureAwait(false);
                await AssertMalformedAsync("direction", occupationShape.SetItem(sectionIndex, [(Direction)2]), "occupation direction is invalid").ConfigureAwait(false);

                Task<Simulation> ReplayAsync(string path) => CommandLog.ReplayCommandJournalToMarkerAsync([(pair.JournalPath, path)], marker,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), TestContext.CancellationToken);

                async Task AssertOccupationAsync(string path, Direction expected)
                {
                    Simulation replay = await ReplayAsync(path).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, TestContext.CancellationToken).ConfigureAwait(false);
                    TrackCircuitState state = TrackCircuitSection.TrackCircuitList[sectionIndex].CircuitState;
                    IReadOnlyDictionary<Train.TrainRouted, Direction> occupations = (IReadOnlyDictionary<Train.TrainRouted, Direction>)occupationProperty.GetValue(state);
                    KeyValuePair<Train.TrainRouted, Direction> entry = occupations.Single();
                    Assert.AreSame(replay.OriginalPlayerTrain, entry.Key.Train);
                    Assert.AreEqual(Direction.Backward, entry.Key.Direction);
                    Assert.AreEqual(expected, entry.Value);
                    Assert.IsTrue(state.Occupied(expected, false));
                    Assert.IsFalse(state.Occupied(expected == Direction.Forward ? Direction.Backward : Direction.Forward, false));
                }

                async Task AssertMalformedAsync(string name, ImmutableArray<ImmutableArray<Direction>> directions, string message)
                {
                    byte[] extension = MemoryPackSerializer.Serialize(directions);
                    byte[] malformed = new byte[occupationOffset + extension.Length + SHA256.HashSizeInBytes];
                    current.AsSpan(0, occupationOffset).CopyTo(malformed);
                    malformed[headerLength] = 12;
                    extension.CopyTo(malformed, occupationOffset);
                    string path = await WriteBaselineAsync(name, malformed).ConfigureAwait(false);
                    InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync(
                        [(pair.JournalPath, path)], marker, (_, _) => throw new AssertFailedException("Malformed occupation must fail before initialization."),
                        TestContext.CancellationToken)).ConfigureAwait(false);
                    Assert.Contains(message, error.Message);
                }

                async Task<string> WriteBaselineAsync(string name, byte[] bytes)
                {
                    int digestOffset = bytes.Length - SHA256.HashSizeInBytes;
                    SHA256.HashData(bytes.AsSpan(headerLength, digestOffset - headerLength), bytes.AsSpan(digestOffset));
                    string path = Path.Combine(directory.FullName, name + ".baseline");
                    await File.WriteAllBytesAsync(path, bytes, TestContext.CancellationToken).ConfigureAwait(false);
                    return path;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        private static int ExploreWeatherAndLaterBaselineMemberSize(Simulation simulator)
        {
            Type baselineType = typeof(CommandLog).Assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalSegmentBaseline", throwOnError: true);
            Type memberType = baselineType.GetProperty("ExploreWeather").PropertyType;
            object value = Activator.CreateInstance(Nullable.GetUnderlyingType(memberType));
            return MemoryPackSerializer.Serialize(memberType, value).Length + sizeof(bool) + MemoryPackSerializer.Serialize(simulator.DrivingSession).Length;
        }

        private async Task<Simulation> StartSignalExploreAsync(SyntheticPathFixture fixture, bool allowClear, Direction direction)
        {
            Simulation simulator = await fixture.CreateSimulatorWithSignal(allowClear, direction, TestContext.CancellationToken).ConfigureAwait(false);
            await StartSignalExploreAsync(simulator, fixture, false).ConfigureAwait(false);
            return simulator;
        }

        private async Task StartSignalExploreAsync(Simulation simulator, SyntheticPathFixture fixture, bool straight)
        {
            PathModel path = straight ? await fixture.GenerateStraightSignalPathAsync(TestContext.CancellationToken).ConfigureAwait(false)
                : await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false);
            simulator.SetExplore(path,
                fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(TestContext.CancellationToken);
            simulator.GamePaused = false;
            simulator.Update(0.05);
        }

        [TestMethod]
        public async Task AcceptedSignalResetNotifiesBeforeRouteAndPermissionAreResetAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AcceptedSignalResetNotifiesBeforeRouteAndPermissionAreResetAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Train train = simulator.PlayerLocomotive.Train;
            SetRequestControlMode(train, TrainControlMode.Explorer);
            simulator.Update(0.05);
            TrackCircuitPartialPathRoute route = train.ValidRoutes[Direction.Forward];
            int count = route.Count;
            int nextSection = route[^1].TrackCircuitSection.Index;

            // The synthetic route has no signal assets. Place a native signal before its final section.
            Signal signal = new Signal(simulator.SignalEnvironment.Signals.Count, SignalCategory.Signal, train.FrontTrackTraveller) { OverridePermission = SignalPermission.Granted };
            simulator.SignalEnvironment.Signals.Add(signal);
            typeof(Signal).GetProperty(nameof(Signal.TrackCircuitNextIndex)).SetValue(signal, nextSection);
            EnumArray<Signal, Direction> signals = (EnumArray<Signal, Direction>)typeof(Train).GetProperty("NextSignalObjects", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);
            signals[Direction.Forward] = signal;

            BeginQueuedReplay(simulator);
            int accepted = 0;
            train.RequestResetSignal(Direction.Forward, () =>
            {
                Assert.HasCount(count, route);
                Assert.AreEqual(SignalPermission.Granted, signal.OverridePermission);
                simulator.Log.TakeOverReplay();
                accepted++;
            });

            Assert.AreEqual(1, accepted);
            Assert.HasCount(count - 1, route);
            Assert.AreEqual(SignalPermission.Denied, signal.OverridePermission);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ExploreJournalReproducesPassingAStopSignalAsync(bool useLegacyResetKey)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReproducesPassingAStopSignalAsync), [useLegacyResetKey], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-explore-spad-");
            CommandJournalRecording recording = null;
            try
            {
                SyntheticPathFixture fixture = new(TestContext, directory.FullName);
                CancellationToken token = TestContext.CancellationToken;
                Simulation live = await fixture.CreateSimulatorWithSignals(false, Direction.Forward, false, 0, true, token).ConfigureAwait(false);
                await StartSignalExploreAsync(live, fixture, true).ConfigureAwait(false);
                Train train = live.OriginalPlayerTrain;
                Signal stop = live.SignalEnvironment.Signals.Single();
                Assert.AreEqual(SignalPermission.Denied, stop.OverridePermission);
                (string JournalPath, string BaselinePath) origin = RetainedPair(directory.FullName, "spad-origin");
                (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "spad-pre-incident");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(origin.JournalPath, origin.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                Assert.IsTrue(live.PlayerLocomotive.TryHandleRecordedReverserKey(true, static () => { }));
                live.PlayerLocomotive.SetTrainBrakeValue(0);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                for (int tick = 0; tick < 240 && train.ControlMode == TrainControlMode.Explorer; tick++)
                    live.Update(0.125);
                AssertIncident(live, stop.Index);
                (double Clock, TrainControlMode Mode, bool Emergency, float Handle, float Pipe, float Cylinder, float Speed, string Authority) incidentBoundary = ObserveResetBoundary(live);
                double clock = live.ClockTime;
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                (string JournalPath, string BaselinePath) rejected = RetainedPair(directory.FullName, "spad-active");
                InvalidOperationException handoff = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, rejected.JournalPath, rejected.BaselinePath, token)).ConfigureAwait(false);
                Assert.Contains("active out-of-control incident", handoff.Message);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(rejected.JournalPath));
                Assert.IsFalse(File.Exists(rejected.BaselinePath));

                TriggerKey(CreateTrainRequestViewer(live), useLegacyResetKey ? UserCommand.GameSwitchManualMode : UserCommand.GameResetOutOfControlMode, KeyEventType.KeyPressed);
                Assert.AreEqual(TrainControlMode.Explorer, train.ControlMode);
                Assert.IsFalse(live.PlayerLocomotive.TrainControlSystem.SimulatorEmergencyBraking);
                Assert.IsFalse(recording.RecordingFailed);
                Guid resetMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(resetMarker));
                (double Clock, TrainControlMode Mode, bool Emergency, float Handle, float Pipe, float Cylinder, float Speed, string Authority) reset = ObserveResetBoundary(live);
                live.Update(0.125);
                Guid steppedMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(steppedMarker));
                (double Clock, TrainControlMode Mode, bool Emergency, float Handle, float Pipe, float Cylinder, float Speed, string Authority) stepped = ObserveResetBoundary(live);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                foreach (int segment in new[] { 1, 2 })
                {
                    Simulation replay = await ReplayAsync(marker, segment).ConfigureAwait(false);
                    Assert.AreEqual(clock, replay.ClockTime);
                    AssertIncident(replay, stop.Index);
                    Assert.AreEqual(reset, ObserveResetBoundary(await ReplayAsync(resetMarker, segment).ConfigureAwait(false)), $"Reset from segment {segment}");
                    Assert.AreEqual(stepped, ObserveResetBoundary(await ReplayAsync(steppedMarker, segment).ConfigureAwait(false)), $"Step from segment {segment}");
                }

                Simulation scriptReset = await ReplayAsync(marker, 2).ConfigureAwait(false);
                Assert.IsTrue(scriptReset.Log.ReplayOwnsInput);
                scriptReset.OriginalPlayerTrain.RequestToggleManualMode();
                Assert.AreEqual(TrainControlMode.Explorer, scriptReset.OriginalPlayerTrain.ControlMode);
                Assert.IsTrue(scriptReset.Log.ReplayOwnsInput, "A native reset must not take over player input.");

                Simulation incident = await ReplayAsync(marker, 2).ConfigureAwait(false);
                incident.Log.TakeOverReplay();
                InvalidOperationException publication = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => incident.Log.StartRecoverableCommandJournalRecordingAsync(
                    rejected.JournalPath, rejected.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(incident), token)).ConfigureAwait(false);
                Assert.Contains("active out-of-control incident", publication.Message);
                Assert.IsFalse(File.Exists(rejected.JournalPath));
                Assert.IsFalse(File.Exists(rejected.BaselinePath));

                foreach (bool wrongIncident in new[] { true, false })
                {
                    Simulation mismatched = await StageAsync(resetMarker, 2).ConfigureAwait(false);
                    ReplayEntryBuffer queued = (ReplayEntryBuffer)typeof(CommandLog).GetField("replayCommands", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(mismatched.Log);
                    IReplayEntry entry = queued.Single(item => item.GetType().Name == "OutOfControlResetInput");
                    if (wrongIncident)
                    {
                        PropertyInfo request = entry.GetType().GetProperty("Request");
                        request.SetValue(entry, ((OutOfControlResetRequest)request.GetValue(entry)) with { IncidentAssetIndex = stop.Index + 1 });
                    }
                    else
                    {
                        PropertyInfo digest = entry.GetType().GetProperty("BoundaryDigest");
                        ImmutableArray<byte> bytes = (ImmutableArray<byte>)digest.GetValue(entry);
                        digest.SetValue(entry, bytes.SetItem(0, (byte)(bytes[0] ^ 1)));
                    }
                    InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(async() => await CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, token).ConfigureAwait(false)).ConfigureAwait(false);
                    Assert.Contains("forward Stop incident and Explore authority", failure.Message);
                    AssertIncident(mismatched, stop.Index);
                    Assert.AreEqual(incidentBoundary, ObserveResetBoundary(mismatched), "A rejected reset must not mutate brakes or authority.");
                }

                Simulation stagedReset = await StageAsync(resetMarker, 2).ConfigureAwait(false);
                ReplayEntryBuffer commands = (ReplayEntryBuffer)typeof(CommandLog).GetField("replayCommands", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(stagedReset.Log);
                IReplayEntry intactReset = commands.Single(item => item.GetType().Name == "OutOfControlResetInput");
                OutOfControlResetRequest decodedReset = (OutOfControlResetRequest)intactReset.GetType().GetProperty("Request").GetValue(intactReset);
                Assert.AreEqual(useLegacyResetKey, decodedReset.LegacyExploreKey);
                Simulation changedAuthority = await ReplayAsync(marker, 2).ConfigureAwait(false);
                Train changedTrain = changedAuthority.OriginalPlayerTrain;
                typeof(Train).GetProperty(nameof(Train.AllowedMaxSpeedMpS)).SetValue(changedTrain, changedTrain.AllowedMaxSpeedMpS + 100f);
                MethodInfo applyReset = typeof(CommandLog).GetMethod("ApplyJournalOutOfControlReset", BindingFlags.Instance | BindingFlags.NonPublic);
                TargetInvocationException rejection = Assert.ThrowsExactly<TargetInvocationException>(() => applyReset.Invoke(changedAuthority.Log, [intactReset]));
                Assert.IsInstanceOfType<InvalidDataException>(rejection.InnerException);
                AssertIncident(changedAuthority, stop.Index);
                Assert.AreEqual(incidentBoundary.Pipe, changedAuthority.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI);
                Assert.AreEqual(incidentBoundary.Cylinder, changedAuthority.PlayerLocomotive.BrakeSystem.GetCylPressurePSI());

                Task<Simulation> StageAsync(Guid checkpoint, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync([origin, successor], checkpoint, null, segment,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token);

                async Task<Simulation> ReplayAsync(Guid checkpoint, int segment)
                {
                    Simulation replay = await StageAsync(checkpoint, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return replay;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }

            static void AssertIncident(Simulation simulator, int signalIndex)
            {
                Train train = simulator.OriginalPlayerTrain;
                Assert.AreEqual(TrainControlMode.OutOfControl, train.ControlMode, $"Speed: {train.SpeedMpS}; distance: {train.DistanceTravelledM}");
                Assert.AreEqual(OutOfControlReason.PassedAtDanger, train.OutOfControlReason);
                Assert.AreEqual(TrainControlMode.Explorer, (TrainControlMode)typeof(Train).GetProperty("ModeBeforeOutOfControl", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train));
                Assert.AreEqual<int?>(signalIndex, (int?)typeof(Train).GetProperty("OutOfControlAssetIndex", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train));
                Assert.IsTrue(simulator.PlayerLocomotive.TrainControlSystem.SimulatorEmergencyBraking);
            }

            static (double Clock, TrainControlMode Mode, bool Emergency, float Handle, float Pipe, float Cylinder, float Speed, string Authority) ObserveResetBoundary(Simulation simulator)
            {
                Train train = simulator.OriginalPlayerTrain;
                Signal signal = simulator.SignalEnvironment.Signals.Single();
                float signalSpeed = (float)typeof(Train).GetProperty("AllowedMaxSpeedSignalMpS", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);
                EnumArray<Signal, Direction> nextSignals = (EnumArray<Signal, Direction>)typeof(Train).GetProperty("NextSignalObjects", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(train);
                string routes = string.Join("/", new[] { Direction.Forward, Direction.Backward }.Select(direction =>
                    $"{train.EndAuthorities[direction].EndAuthorityType}:{train.EndAuthorities[direction].LastReservedSection}:{train.EndAuthorities[direction].Distance:R}:"
                    + string.Join(",", train.ValidRoutes[direction].Select(element => $"{element.TrackCircuitSection.Index}:{element.Direction}"))));
                string circuits = string.Join(",", TrackCircuitSection.TrackCircuitList.Select(section =>
                    $"{section.Index}:{section.CircuitState.TrainReserved?.Train.Number}:{section.CircuitState.TrainReserved?.Direction}:"
                    + $"{section.CircuitState.SignalReserved}:{section.CircuitState.Occupied(Direction.Forward, false)}:{section.CircuitState.Occupied(Direction.Backward, false)}"));
                return (simulator.ClockTime, train.ControlMode, simulator.PlayerLocomotive.TrainControlSystem.SimulatorEmergencyBraking,
                    simulator.PlayerLocomotive.TrainBrakeController.CurrentValue, simulator.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI,
                    simulator.PlayerLocomotive.BrakeSystem.GetCylPressurePSI(), train.SpeedMpS,
                    $"{routes}/{circuits}/{signal.SignalLR(SignalFunctionType.Normal)}:{signal.OverridePermission}:{signal.EnabledTrain?.Direction}/"
                    + $"{train.AllowedMaxSpeedMpS:R}:{signalSpeed:R}:{nextSignals[Direction.Forward]?.Index}:{nextSignals[Direction.Backward]?.Index}");
            }
        }

        [TestMethod]
        public async Task OutOfControlResetRoundTripsAndRejectsADifferentIncidentAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OutOfControlResetRoundTripsAndRejectsADifferentIncidentAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-reset-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "reset" + FileNameExtensions.ReplayFile);
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                Viewer viewer = CreateTrainRequestViewer(live);
                EnterOutOfControl(viewer.PlayerTrain, 17);
                TriggerKey(viewer, UserCommand.GameResetOutOfControlMode, KeyEventType.KeyPressed);
                Assert.AreEqual(TrainControlMode.Explorer, viewer.PlayerTrain.ControlMode);
                Assert.IsFalse(live.PlayerLocomotive.TrainControlSystem.SimulatorEmergencyBraking);
                double clock = live.ClockTime;
                await live.Log.CaptureReplaySave(path, clock).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);

                foreach (int incidentAssetIndex in new[] { 17, 18 })
                {
                    Simulation playback = await CreateExploreAsync().ConfigureAwait(false);
                    Train train = playback.PlayerLocomotive.Train;
                    EnterOutOfControl(train, incidentAssetIndex);
                    await playback.Log.LoadReplayHistoryAsync(path, clock, TestContext.CancellationToken).ConfigureAwait(false);
                    ReplayEntry<OutOfControlResetRequest> entry = Assert.IsInstanceOfType<ReplayEntry<OutOfControlResetRequest>>(playback.Log.ReplayHistory[0]);
                    Assert.AreEqual(OutOfControlReason.MisalignedSwitch, entry.Payload.Reason);
                    Assert.AreEqual(17, entry.Payload.IncidentAssetIndex);
                    Assert.ThrowsExactly<InvalidDataException>(() => playback.Log.PrepareManualReplay(1));
                    playback.Log.PrepareManualReplay(0);
                    playback.Log.BeginReplay(false, 0);
                    if (incidentAssetIndex == 17)
                    {
                        playback.Update(0, ReplayWaitMode.Accelerated);
                        Assert.AreEqual(TrainControlMode.Explorer, train.ControlMode);
                        Assert.IsFalse(playback.PlayerLocomotive.TrainControlSystem.SimulatorEmergencyBraking);
                    }
                    else
                    {
                        Assert.ThrowsExactly<InvalidDataException>(() => playback.Update(0, ReplayWaitMode.Accelerated));
                        Assert.AreEqual(TrainControlMode.OutOfControl, train.ControlMode);
                        Assert.IsTrue(playback.PlayerLocomotive.TrainControlSystem.SimulatorEmergencyBraking);
                    }
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        private static void EnterOutOfControl(Train train, int incidentAssetIndex)
            => typeof(Train).GetMethod("SetTrainOutOfControl", BindingFlags.Instance | BindingFlags.NonPublic, [typeof(OutOfControlReason), typeof(int?)])
                .Invoke(train, [OutOfControlReason.MisalignedSwitch, incidentAssetIndex]);

        private static Viewer CreateTrainRequestViewer(Simulation simulator)
        {
            CreateRefillViewer(simulator, out Viewer viewer);
            typeof(Viewer).GetMethod("RegisterTrainRequestBindings", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(viewer, null);
            return viewer;
        }

        private static void SetRequestControlMode(Train train, TrainControlMode mode) => typeof(Train).GetProperty(nameof(Train.ControlMode)).SetValue(train, mode);
    }
}