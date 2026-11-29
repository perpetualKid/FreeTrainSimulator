using System;
using System.Reflection;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;

using GetText;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding;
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
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RejectedTrainRequestBindingsPreserveReplayAndNativeFeedbackAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateTrainRequestViewer(simulator);
            Train train = viewer.PlayerTrain;
            SetRequestControlMode(train, TrainControlMode.Explorer);
            ICommand suffix = BeginQueuedReplay(simulator);
            int recorded = simulator.Log.CommandList.Count;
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
            Assert.HasCount(1, simulator.ReplayCommandList);
            Assert.AreSame(suffix, simulator.ReplayCommandList[0]);
            Assert.HasCount(recorded, simulator.Log.CommandList);
        }

        [TestMethod]
        public async Task AcceptedManualRequestNotifiesBeforeChangingModeAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AcceptedManualRequestNotifiesBeforeChangingModeAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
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
            Assert.IsEmpty(simulator.ReplayCommandList);
            Assert.AreEqual(TrainControlMode.Manual, train.ControlMode);
        }

        [TestMethod]
        public async Task AcceptedManualKeyTakesOverButNativeRequestDoesNotAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AcceptedManualKeyTakesOverButNativeRequestDoesNotAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateTrainRequestViewer(simulator);
            Train train = viewer.PlayerTrain;
            SetRequestControlMode(train, TrainControlMode.AutoNode);
            ICommand suffix = BeginQueuedReplay(simulator);
            train.RequestToggleManualMode();
            Assert.AreEqual(TrainControlMode.Manual, train.ControlMode);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            Assert.AreSame(suffix, simulator.ReplayCommandList[0]);

            SetRequestControlMode(train, TrainControlMode.AutoNode);
            TriggerKey(viewer, UserCommand.GameSwitchManualMode, KeyEventType.KeyPressed);
            Assert.AreEqual(TrainControlMode.Manual, train.ControlMode);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.IsEmpty(simulator.ReplayCommandList);
        }

        [TestMethod]
        public async Task AcceptedSignalResetNotifiesBeforeRouteAndPermissionAreResetAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AcceptedSignalResetNotifiesBeforeRouteAndPermissionAreResetAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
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

        private static Viewer CreateTrainRequestViewer(Simulation simulator)
        {
            CreateRefillViewer(simulator, out Viewer viewer);
            typeof(Viewer).GetMethod("RegisterTrainRequestBindings", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(viewer, null);
            return viewer;
        }

        private static void SetRequestControlMode(Train train, TrainControlMode mode) =>
            typeof(Train).GetProperty(nameof(Train.ControlMode)).SetValue(train, mode);
    }
}