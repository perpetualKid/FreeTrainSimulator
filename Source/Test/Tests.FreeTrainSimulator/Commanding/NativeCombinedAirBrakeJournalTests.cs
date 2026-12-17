using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CombinedAirBrakeReplaysNotchedAndCrossSplitInputsAsync(bool manualCruise)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CombinedAirBrakeReplaysNotchedAndCrossSplitInputsAsync), [manualCruise], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-combined-air-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, manualCruise ? """

                    ORTSCruiseControl ( TrainBrakeCommandHasPriorityOverCruiseControl ( 0 ) )
                    """ : string.Empty, "Combined_Control ( 0 1 0.5 throttle train )", token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                if (manualCruise)
                    locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Manual;
                AssertCombinedAirControls(locomotive, 0, 0, 0);
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                int takeovers = 0;
                Set(float.NaN);
                Set(0.5f);
                Assert.AreEqual(0, takeovers);
                Set(0.53125f);
                AssertCombinedAirControls(locomotive, 0, 0, 0.0625f);
                Set(0.53125f); // Same mapped value, even though the displayed handle still sits at the split.
                Assert.AreEqual(1, takeovers);
                Guid notched = Mark();

                Set(0.75f);
                AssertCombinedAirControls(locomotive, 0, 0.5f, 0.5f);
                Guid applied = Mark();
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                Set(0.25f); // An applied brake retains the whole handle until it releases.
                AssertCombinedAirControls(locomotive, 0, 0, 0);
                Guid released = Mark();
                Set(0.25f);
                AssertCombinedAirControls(locomotive, 0.5f, 0, 0);
                Set(0.75f); // A powered locomotive reaches idle before it can apply the brake.
                AssertCombinedAirControls(locomotive, 0, 0, 0);
                Set(0.75f);
                AssertCombinedAirControls(locomotive, 0, 0.5f, 0.5f);
                Assert.AreEqual(6, takeovers);
                live.Update(0.125);
                float liveBrakePipePressure = locomotive.BrakeSystem.BrakeLine1PressurePSI;
                Guid updated = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation replayNotched = await Replay(notched, 1).ConfigureAwait(false);
                AssertCombinedAirControls(replayNotched.PlayerLocomotive, 0, 0, 0.0625f);
                Simulation replayApplied = await Replay(applied, 1).ConfigureAwait(false);
                AssertCombinedAirControls(replayApplied.PlayerLocomotive, 0, 0.5f, 0.5f);
                Simulation replayReleased = await Stage(released, 2).ConfigureAwait(false);
                Assert.AreEqual(0.5f, (await replayReleased.PlayerLocomotive.TrainBrakeController.Snapshot().ConfigureAwait(false)).PreviousNotchValue);
                Assert.IsTrue(replayReleased.Log.ReplayOwnsInput);
                replayReleased.Log.SetCabCombinedAirBrake(replayReleased.PlayerLocomotive, 0.75f, replayReleased.Log.TakeOverReplay);
                Assert.IsTrue(replayReleased.Log.ReplayOwnsInput);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replayReleased, token).ConfigureAwait(false);
                AssertCombinedAirControls(replayReleased.PlayerLocomotive, 0, 0, 0);
                Assert.AreEqual(replayApplied.ClockTime, replayReleased.ClockTime);
                foreach (int startSegment in new[] { 1, 2 })
                {
                    Simulation replayUpdated = await Replay(updated, startSegment).ConfigureAwait(false);
                    AssertCombinedAirControls(replayUpdated.PlayerLocomotive, 0, 0.5f, 0.5f);
                    Assert.AreEqual(liveBrakePipePressure, replayUpdated.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI);
                    Assert.AreEqual(locomotive.TrainControlSystem.VigilanceAlarm, replayUpdated.PlayerLocomotive.TrainControlSystem.VigilanceAlarm);
                }

                Simulation changedSplit = await Stage(released, 2).ConfigureAwait(false);
                changedSplit.PlayerLocomotive.CombinedControlSplitPosition = 0.4f;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changedSplit, token)).ConfigureAwait(false);
                AssertCombinedAirControls(changedSplit.PlayerLocomotive, 0, 0.5f, 0.5f);

                Simulation changedBranch = await Stage(released, 2).ConfigureAwait(false);
                changedBranch.PlayerLocomotive.TrainBrakeController.SetValue(0);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changedBranch, token)).ConfigureAwait(false);
                AssertCombinedAirControls(changedBranch.PlayerLocomotive, 0, 0, 0);

                void Set(float value) => live.Log.SetCabCombinedAirBrake(locomotive, value, () => takeovers++);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> Stage(Guid marker, int startSegment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, startSegment,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);

                async Task<Simulation> Replay(Guid marker, int startSegment)
                {
                    Simulation replay = await Stage(marker, startSegment).ConfigureAwait(false);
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
        }

        [TestMethod]
        [DataRow(SpeedRegulatorMode.Manual)]
        [DataRow(SpeedRegulatorMode.Auto)]
        public async Task CombinedAirBrakePreservesLegacyCruiseBrakePriorityAsync(SpeedRegulatorMode mode)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CombinedAirBrakePreservesLegacyCruiseBrakePriorityAsync), [mode], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false,
                "\r\nORTSCruiseControl ( TrainBrakeCommandHasPriorityOverCruiseControl ( 1 ) )", "Combined_Control ( 0 1 0.5 throttle train )", token).ConfigureAwait(false);
            MSTSLocomotive locomotive = live.PlayerLocomotive;
            locomotive.CruiseControl.SpeedRegulatorMode = mode;
            int takeovers = 0;
            live.Log.SetCabCombinedAirBrake(locomotive, 0.75f, () => takeovers++);
            Assert.AreEqual(1, takeovers);
            AssertCombinedAirControls(locomotive, 0, 0.5f, 0.5f);
            Assert.AreEqual(mode, locomotive.CruiseControl.SpeedRegulatorMode);
            Assert.IsTrue(locomotive.CruiseControl.TrainBrakePriority);
        }

        private static void AssertCombinedAirControls(MSTSLocomotive locomotive, float throttle, float brake, float intermediateBrake)
        {
            Assert.AreEqual(throttle, locomotive.ThrottleController.CurrentValue);
            Assert.AreEqual(throttle, locomotive.ThrottleController.IntermediateValue);
            Assert.AreEqual(brake, locomotive.TrainBrakeController.CurrentValue);
            Assert.AreEqual(intermediateBrake, locomotive.TrainBrakeController.IntermediateValue);
        }
    }
}