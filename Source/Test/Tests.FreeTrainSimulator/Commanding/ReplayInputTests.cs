using System;
using System.Reflection;
using System.Runtime.CompilerServices;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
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
            Viewer viewer = CreateViewer(100);
            viewer.Log.BeginReplay(true, 0);
            viewer.Log.Update(viewer.Simulator.PendingReplayEntries);
            Assert.IsTrue(viewer.Log.ReplayCutoff);
            viewer.Simulator.GamePaused = true;

            viewer.TakeOverReplay();

            Assert.IsFalse(viewer.Simulator.GamePaused);
            Assert.IsFalse(viewer.Log.ReplayCutoff);
            Assert.IsFalse(viewer.Log.ReplayActive);
            Assert.IsFalse(viewer.Simulator.PlayerIsInCab);
            Assert.IsEmpty(viewer.Simulator.PendingReplayEntries);
            Assert.HasCount(1, viewer.Log.ReplayHistory);
        }

        [TestMethod]
        public void ExplicitReplayContinuationRetainsTheExcludedSuffix()
        {
            Viewer viewer = CreateViewer(100);
            viewer.Log.BeginReplay(true, 0);
            viewer.Log.Update(viewer.Simulator.PendingReplayEntries);
            viewer.Simulator.GamePaused = true;
            viewer.Log.SuspendReplay();

            viewer.ContinueReplay();

            Assert.IsFalse(viewer.Log.ReplayCutoff);
            Assert.IsFalse(viewer.Simulator.GamePaused);
            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.AreEqual(ReplayPlaybackState.Running, viewer.Log.Status);
            Assert.HasCount(1, viewer.Simulator.PendingReplayEntries);
            Assert.HasCount(1, viewer.Log.ReplayHistory);
        }

        [TestMethod]
        public void KeyboardPauseSuspendsAndResumesReplayWithoutTakingControl()
        {
            Viewer viewer = CreateViewer(101);
            Action togglePause = typeof(Viewer).GetMethod("ToggleGamePause", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action>(viewer);

            togglePause();

            Assert.IsTrue(viewer.Simulator.GamePaused);
            Assert.AreEqual(ReplayPlaybackState.Suspended, viewer.Log.Status);
            Assert.HasCount(1, viewer.Simulator.PendingReplayEntries);

            togglePause();

            Assert.IsFalse(viewer.Simulator.GamePaused);
            Assert.AreEqual(ReplayPlaybackState.Running, viewer.Log.Status);
            Assert.IsTrue(viewer.Log.ReplayActive);
            Assert.HasCount(1, viewer.Simulator.PendingReplayEntries);
        }

        [TestMethod]
        public void KeyboardPauseCannotBypassTheRecoveryCutoff()
        {
            Viewer viewer = CreateViewer(100);
            viewer.Log.BeginReplay(true, 0);
            viewer.Log.Update(viewer.Simulator.PendingReplayEntries);
            viewer.Simulator.GamePaused = true;

            typeof(Viewer).GetMethod("ToggleGamePause", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Action>(viewer)();

            Assert.IsTrue(viewer.Simulator.GamePaused);
            Assert.IsTrue(viewer.Log.ReplayCutoff);
            Assert.AreEqual(ReplayPlaybackState.Cutoff, viewer.Log.Status);
            Assert.HasCount(1, viewer.Simulator.PendingReplayEntries);
        }

        private static Viewer CreateViewer(double commandTime)
        {
            Simulation simulator = (Simulation)RuntimeHelpers.GetUninitializedObject(typeof(Simulation));
            simulator.ClockTime = 100;
            ReplayEntryBuffer replay = new ReplayEntryBuffer
            {
                new ReplayEntry<CameraReplayRequest>(commandTime, new CameraReplayRequest { Action = CameraReplayAction.EnterCab, X = 0, Y = 0, Z = 0, Duration = 0 }),
            };
            typeof(Simulation).GetField("<PendingReplayEntries>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(simulator, replay);
            simulator.Log = new CommandLog(simulator);
            simulator.Log.ReplayHistory.Add(new ReplaySaveMarker(99, "checkpoint"));
            simulator.Log.BeginReplay(false, 0);
            Viewer viewer = (Viewer)RuntimeHelpers.GetUninitializedObject(typeof(Viewer));
            typeof(Viewer).GetProperty(nameof(Viewer.Simulator)).SetValue(viewer, simulator);
            return viewer;
        }
    }
}
