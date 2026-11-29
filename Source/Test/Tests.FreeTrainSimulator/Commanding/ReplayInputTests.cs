using System;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;

using Microsoft.VisualStudio.TestTools.UnitTesting;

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
