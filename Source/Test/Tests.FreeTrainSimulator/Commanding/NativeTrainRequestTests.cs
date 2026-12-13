using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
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
                CommandJournalRecovery.AdvanceToMarker(replay, TestContext.CancellationToken);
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
                ImmutableArray<ImmutableArray<Direction>> occupationShape = await JournalOccupationPayloadShapeAsync(live).ConfigureAwait(false);
                int occupationBytes = MemoryPackSerializer.Serialize(occupationShape).Length;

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
                int occupationOffset = current.Length - SHA256.HashSizeInBytes - occupationBytes;
                Assert.AreEqual((byte)12, current[headerLength]);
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
                    CommandJournalRecovery.AdvanceToMarker(replay, TestContext.CancellationToken);
                    TrackCircuitState state = TrackCircuitSection.TrackCircuitList[sectionIndex].CircuitState;
                    PropertyInfo occupationProperty = typeof(TrackCircuitState).GetProperty("OccupationState", BindingFlags.Instance | BindingFlags.NonPublic);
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

        private async Task<Simulation> StartSignalExploreAsync(SyntheticPathFixture fixture, bool allowClear, Direction direction)
        {
            Simulation simulator = await fixture.CreateSimulatorWithSignal(allowClear, direction, TestContext.CancellationToken).ConfigureAwait(false);
            simulator.SetExplore(await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false),
                fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(TestContext.CancellationToken);
            simulator.GamePaused = false;
            simulator.Update(0.05);
            return simulator;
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