using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;

using FreeTrainSimulator.Common.Input;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class ReplayInputTests
    {
        [TestMethod]
        [DataRow(UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed)]
        [DataRow(UserCommand.ControlTrainBrakeIncrease, KeyEventType.KeyPressed)]
        [DataRow(UserCommand.ControlThrottleIncrease, KeyEventType.KeyReleased)]
        [DataRow(UserCommand.GameChangeCab, KeyEventType.KeyPressed)]
        [DataRow(UserCommand.DebugClockForwards, KeyEventType.KeyPressed)]
        [DataRow(UserCommand.DebugResetWheelSlip, KeyEventType.KeyPressed)]
        [DataRow(UserCommand.DebugToggleAdvancedAdhesion, KeyEventType.KeyPressed)]
        public void LiveKeyboardControlsAbandonReplayBeforeTheHandlerMutatesState(UserCommand command, KeyEventType keyEventType)
        {
            Viewer viewer = CreateViewer();
            UserCommandController<UserCommand> controller = CreateController(viewer);
            int mutations = 0;
            controller.AddEvent(command, keyEventType, () =>
            {
                Assert.IsFalse(viewer.Log.ReplayActive);
                Assert.IsEmpty(viewer.Simulator.ReplayCommandList);
                Assert.AreEqual(ReplayPlaybackState.Inactive, viewer.Log.Status);
                mutations++;
            });

            Trigger(controller, command, keyEventType);

            Assert.AreEqual(1, mutations);
            Assert.HasCount(1, viewer.Log.CommandList);
        }

        [TestMethod]
        [DataRow(AnalogUserCommand.Throttle)]
        [DataRow(AnalogUserCommand.TrainBrake)]
        [DataRow(AnalogUserCommand.EngineBrake)]
        [DataRow(AnalogUserCommand.Direction)]
        [DataRow(AnalogUserCommand.Wiper)]
        public void LiveAnalogControlsAbandonReplayBeforeTheHandlerMutatesState(AnalogUserCommand command)
        {
            Viewer viewer = CreateViewer();
            UserCommandController<UserCommand> controller = CreateController(viewer);
            int mutations = 0;
            controller.AddEvent(command, (UserCommandArgs args, GameTime time) =>
            {
                Assert.IsFalse(viewer.Log.ReplayActive);
                Assert.IsEmpty(viewer.Simulator.ReplayCommandList);
                mutations++;
            });

            Trigger(controller, command);

            Assert.AreEqual(1, mutations);
            Assert.HasCount(1, viewer.Log.CommandList);
        }

        [TestMethod]
        [DataRow(UserCommand.CameraCab)]
        [DataRow(UserCommand.DisplayHUD)]
        [DataRow(UserCommand.DebugSpeedUp)]
        [DataRow(UserCommand.GameSave)]
        public void PresentationSaveAndReplaySpeedInputsRetainTheReplaySuffix(UserCommand command)
        {
            Viewer viewer = CreateViewer();
            UserCommandController<UserCommand> controller = CreateController(viewer);
            int executions = 0;
            controller.AddEvent(command, KeyEventType.KeyPressed, () => executions++);

            Trigger(controller, command, KeyEventType.KeyPressed);

            Assert.AreEqual(1, executions);
            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void HigherLayerSuppressionDoesNotTriggerBaseReplayTakeover(bool handlesCommand)
        {
            Viewer viewer = CreateViewer();
            UserCommandController<UserCommand> controller = CreateController(viewer);
            UserCommandController<UserCommand> higherLayer = controller.AddTopLayerController();
            higherLayer.SuppressDownLevelEventHandling = !handlesCommand;
            int baseExecutions = 0;
            int layerExecutions = 0;
            higherLayer.AddEvent(UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed, (UserCommandArgs args, GameTime time) =>
            {
                layerExecutions++;
                args.Handled = handlesCommand;
            });
            controller.AddEvent(UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed, () => baseExecutions++);

            Trigger(controller, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);

            Assert.AreEqual(1, layerExecutions);
            Assert.AreEqual(0, baseExecutions);
            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void CommandsWithoutHandlersDoNotTriggerTakeover()
        {
            Viewer viewer = CreateViewer();
            UserCommandController<UserCommand> controller = CreateController(viewer);

            Trigger(controller, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);
            Trigger(controller, AnalogUserCommand.Throttle);

            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void KeyboardObserverRunsAfterHigherLayersAndImmediatelyBeforeTheBaseHandler()
        {
            UserCommandController<UserCommand> controller = new UserCommandController<UserCommand>();
            List<string> order = new List<string>();
            controller.AddTopLayerController().AddEvent(UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed, () => order.Add("layer"));
            controller.UserCommandExecuting += (command, key, args) => order.Add("observer");
            controller.AddEvent(UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed, () => order.Add("handler"));

            Trigger(controller, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);

            Assert.AreSequenceEqual(new[] { "layer", "observer", "handler" }, order);
        }

        [TestMethod]
        public void ManualPauseSurvivesLiveControlTakeover()
        {
            Viewer viewer = CreateViewer();
            viewer.Simulator.GamePaused = true;
            viewer.Log.SuspendReplay();
            UserCommandController<UserCommand> controller = CreateController(viewer);
            controller.AddEvent(UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed, () => Assert.IsTrue(viewer.Simulator.GamePaused));

            Trigger(controller, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);

            Assert.IsTrue(viewer.Simulator.GamePaused);
            Assert.IsFalse(viewer.Log.ReplayActive);
            Assert.IsEmpty(viewer.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void TakingControlAtTheCutoffReleasesOnlyTheRecoveryPause()
        {
            Viewer viewer = CreateViewer();
            viewer.Simulator.ReplayCommandList[0].Time = viewer.Simulator.ClockTime;
            viewer.Log.BeginReplay(true, 0);
            viewer.Log.Update(viewer.Simulator.ReplayCommandList);
            Assert.IsTrue(viewer.Log.ReplayCutoff);
            viewer.Simulator.GamePaused = true;

            viewer.TakeOverReplay();

            Assert.IsFalse(viewer.Simulator.GamePaused);
            Assert.IsFalse(viewer.Log.ReplayCutoff);
            Assert.IsFalse(viewer.Log.ReplayActive);
            Assert.IsEmpty(viewer.Simulator.ReplayCommandList);
            Assert.HasCount(1, viewer.Log.CommandList);
        }

        [TestMethod]
        public void ExplicitReplayContinuationRetainsTheExcludedSuffix()
        {
            Viewer viewer = CreateViewer();
            viewer.Simulator.ReplayCommandList[0].Time = viewer.Simulator.ClockTime;
            viewer.Log.BeginReplay(true, 0);
            viewer.Log.Update(viewer.Simulator.ReplayCommandList);
            viewer.Simulator.GamePaused = true;
            viewer.Log.SuspendReplay();

            viewer.ContinueReplay();

            Assert.IsFalse(viewer.Log.ReplayCutoff);
            Assert.IsFalse(viewer.Simulator.GamePaused);
            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.AreEqual(ReplayPlaybackState.Running, viewer.Log.Status);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);
            Assert.HasCount(1, viewer.Log.CommandList);
        }

        [TestMethod]
        public void KeyboardPauseSuspendsAndResumesReplayWithoutTakingControl()
        {
            Viewer viewer = CreateViewer();
            Action togglePause = typeof(Viewer).GetMethod("ToggleGamePause", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action>(viewer);

            togglePause();

            Assert.IsTrue(viewer.Simulator.GamePaused);
            Assert.AreEqual(ReplayPlaybackState.Suspended, viewer.Log.Status);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);

            togglePause();

            Assert.IsFalse(viewer.Simulator.GamePaused);
            Assert.AreEqual(ReplayPlaybackState.Running, viewer.Log.Status);
            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void KeyboardPauseCannotBypassTheRecoveryCutoff()
        {
            Viewer viewer = CreateViewer();
            viewer.Simulator.ReplayCommandList[0].Time = viewer.Simulator.ClockTime;
            viewer.Log.BeginReplay(true, 0);
            viewer.Log.Update(viewer.Simulator.ReplayCommandList);
            viewer.Simulator.GamePaused = true;

            typeof(Viewer).GetMethod("ToggleGamePause", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action>(viewer)();

            Assert.IsTrue(viewer.Simulator.GamePaused);
            Assert.IsTrue(viewer.Log.ReplayCutoff);
            Assert.AreEqual(ReplayPlaybackState.Cutoff, viewer.Log.Status);
            Assert.HasCount(1, viewer.Simulator.ReplayCommandList);
        }

        private static Viewer CreateViewer()
        {
            Simulation simulator = (Simulation)RuntimeHelpers.GetUninitializedObject(typeof(Simulation));
            simulator.ClockTime = 100;
            Collection<ICommand> replay = new Collection<ICommand>() { new TestControlCommand(101) };
            typeof(Simulation).GetField("<ReplayCommandList>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(simulator, replay);
            simulator.Log = new CommandLog(simulator);
            simulator.Log.CommandList.Add(new TestControlCommand(99));
            simulator.Log.BeginReplay(false, 0);
            Viewer viewer = (Viewer)RuntimeHelpers.GetUninitializedObject(typeof(Viewer));
            typeof(Viewer).GetProperty(nameof(Viewer.Simulator)).SetValue(viewer, simulator);
            return viewer;
        }

        private static UserCommandController<UserCommand> CreateController(Viewer viewer)
        {
            UserCommandController<UserCommand> controller = new UserCommandController<UserCommand>();
            controller.UserCommandExecuting += typeof(Viewer).GetMethod("TakeOverReplayBeforeUserCommand", BindingFlags.Instance | BindingFlags.NonPublic)
                .CreateDelegate<Action<UserCommand, KeyEventType, UserCommandArgs>>(viewer);
            controller.AnalogCommandExecuting += typeof(Viewer).GetMethod("TakeOverReplayBeforeAnalogCommand", BindingFlags.Instance | BindingFlags.NonPublic)
                .CreateDelegate<Action<AnalogUserCommand, UserCommandArgs>>(viewer);
            return controller;
        }

        private static void Trigger(UserCommandController<UserCommand> controller, UserCommand command, KeyEventType keyEventType)
        {
            typeof(UserCommandController<UserCommand>).GetMethod("Trigger", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(UserCommand), typeof(KeyEventType), typeof(UserCommandArgs), typeof(GameTime) }, null)
                .Invoke(controller, new object[] { command, keyEventType, UserCommandArgs.Empty, new GameTime() });
        }

        private static void Trigger(UserCommandController<UserCommand> controller, AnalogUserCommand command)
        {
            typeof(UserCommandController<UserCommand>).GetMethod("Trigger", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(AnalogUserCommand), typeof(UserCommandArgs), typeof(GameTime) }, null)
                .Invoke(controller, new object[] { command, UserCommandArgs.Empty, new GameTime() });
        }

        private sealed class TestControlCommand : ICommand
        {
            public double Time { get; set; }

            public TestControlCommand(double time)
            {
                Time = time;
            }

            public void Redo()
            {
                Assert.Fail("The unapplied replay suffix must not execute during live-input takeover.");
            }

            public void Report()
            {
            }
        }
    }
}