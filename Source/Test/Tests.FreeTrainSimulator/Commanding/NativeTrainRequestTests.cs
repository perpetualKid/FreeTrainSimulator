using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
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