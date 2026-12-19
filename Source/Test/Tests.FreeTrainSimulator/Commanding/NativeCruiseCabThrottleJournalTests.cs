using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Models.SaveState;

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
        public async Task CruiseCabThrottleReplaysAutoSpeedKeyEdgesAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottleReplaysAutoSpeedKeyEdgesAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-speed-key-");
            (string journalPath, string baselinePath) = RetainedPair(directory.FullName, "root");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """
                    ORTSCruiseControl (
                        MaxForcePercentUnits ( 1 )
                        StartInAutoMode ( 1 )
                        UseThrottleAsSpeedSelector ( 1 )
                        NominalSpeedStep ( 5 )
                        TrainBrakeCommandHasPriorityOverCruiseControl ( 1 )
                    )
                    """, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive cab = live.PlayerLocomotive;
                Guid session = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                cab.HandleLiveThrottleKey(false, true, () => Assert.Fail("Zero speed and zero throttle must not claim input."));
                cab.HandleLiveThrottleKey(true, true, () => { });
                cab.HandleLiveThrottleKey(true, false, () => { }); // At zero, native key-up stops the physical controller, not the speed hold.
                Guid held = Mark();
                for (int step = 0; step < 16; step++)
                    live.Update(0.125);
                cab.StartThrottleIncrease();
                cab.StopThrottleIncrease();
                float raised = cab.CruiseControl.SelectedSpeedMpS;
                Assert.IsGreaterThan(0, raised);
                Guid released = Mark();
                cab.StartThrottleDecrease();
                Assert.AreEqual(1f, cab.ThrottleController.CurrentValue);
                Guid decreased = Mark();
                live.Update(0.125);
                float afterStepSpeed = cab.CruiseControl.SelectedSpeedMpS;
                float afterStepMu = cab.Train.MUThrottlePercent;
                Guid afterStep = Mark();
                for (int step = 0; step < 31; step++)
                    live.Update(0.125);
                Assert.AreEqual(0f, cab.CruiseControl.SelectedSpeedMpS);
                cab.StopThrottleDecrease();
                float mu = cab.Train.MUThrottlePercent;
                Guid zero = Mark();
                Assert.AreNotEqual(cab.ThrottleController.CurrentValue, cab.ThrottleController.IntermediateValue);
                (string successorJournal, string successorBaseline) = RetainedPair(directory.FullName, "successor");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successorJournal, successorBaseline, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(successorBaseline));
                cab.StartThrottleIncrease();
                live.Update(0.125);
                float beforeBrakeRelease = cab.CruiseControl.SelectedSpeedMpS;
                Assert.IsGreaterThan(0, beforeBrakeRelease);
                cab.SetTrainBrakeValue(0.8f);
                Assert.IsTrue(cab.CruiseControl.TrainBrakePriority);
                cab.HandleLiveThrottleKey(true, false, () => { });
                live.Update(0.125);
                Assert.AreEqual(beforeBrakeRelease, cab.CruiseControl.SelectedSpeedMpS);
                Guid brakeRelease = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                Simulation atHold = await ReplayAsync(held).ConfigureAwait(false);
                Assert.IsTrue(atHold.Log.ReplayOwnsInput);
                atHold.PlayerLocomotive.HandleLiveThrottleKey(true, false, () => Assert.Fail("Key-up must not claim playback."));
                atHold.Log.TakeOverReplay();
                atHold.Update(0.5);
                Assert.AreEqual(0f, atHold.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

                Simulation atRelease = await ReplayAsync(released).ConfigureAwait(false);
                Assert.AreEqual(raised, atRelease.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Simulation atDecrease = await ReplayAsync(decreased).ConfigureAwait(false);
                Assert.AreEqual(raised, atDecrease.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(1f, atDecrease.PlayerLocomotive.ThrottleController.CurrentValue);
                Simulation atUpdate = await ReplayAsync(afterStep).ConfigureAwait(false);
                Assert.AreEqual(afterStepSpeed, atUpdate.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(afterStepMu, atUpdate.PlayerLocomotive.Train.MUThrottlePercent);
                Simulation atZero = await ReplayAsync(zero).ConfigureAwait(false);
                Assert.AreEqual(0f, atZero.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(mu, atZero.PlayerLocomotive.Train.MUThrottlePercent);
                Simulation afterBrake = await ReplayAsync(brakeRelease).ConfigureAwait(false);
                Assert.AreEqual(beforeBrakeRelease, afterBrake.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(0.8f, afterBrake.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                Guid Mark()
                {
                    Guid checkpoint = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(checkpoint));
                    return checkpoint;
                }

                async Task<Simulation> ReplayAsync(Guid marker)
                {
                    Simulation simulator = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker, session, 1,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, token).ConfigureAwait(false);
                    return simulator;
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
        public async Task CruiseCabThrottleReplaysAutoForceKeyEdgesAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottleReplaysAutoForceKeyEdgesAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-force-key-");
            (string journalPath, string baselinePath) = RetainedPair(directory.FullName, "root");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """

                    ORTSCruiseControl (
                        MaxForcePercentUnits ( 1 )
                        StartInAutoMode ( 1 )
                        UseThrottleAsForceSelector ( 1 )
                        ThrottleNeutralPosition ( 1 )
                    )
                    """, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive cab = live.PlayerLocomotive;
                Guid session = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                cab.HandleLiveThrottleKey(true, true, () => { });
                Guid held = Mark();
                live.Update(0.5);
                float raised = cab.CruiseControl.SelectedMaxAccelerationPercent;
                Assert.IsTrue(raised > 0 && raised < 100);
                cab.HandleLiveThrottleKey(true, true, () => { });
                live.Update(0.125);
                cab.StopThrottleIncrease();
                float releasedForce = cab.CruiseControl.SelectedMaxAccelerationPercent;
                Guid released = Mark();
                live.Update(0.5);
                Assert.AreEqual(releasedForce, cab.CruiseControl.SelectedMaxAccelerationPercent);

                cab.StartThrottleDecrease();
                live.Update(0.125);
                Assert.AreEqual(100f, cab.CruiseControl.SelectedMaxAccelerationPercent);
                cab.StopThrottleDecrease();
                Guid lowered = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                Simulation replay = await ReplayAsync(held).ConfigureAwait(false);
                MSTSLocomotive replayCab = replay.PlayerLocomotive;
                Assert.AreEqual(0f, replayCab.CruiseControl.SelectedMaxAccelerationPercent);
                Assert.IsTrue((await replayCab.CruiseControl.Snapshot().ConfigureAwait(false)).MaxForceIncreasing);
                replayCab.HandleLiveThrottleKey(true, false, () => Assert.Fail("A live release must not take over a replay hold."));
                Assert.IsTrue((await replayCab.CruiseControl.Snapshot().ConfigureAwait(false)).MaxForceIncreasing);
                replay.Log.TakeOverReplay();
                replay.Update(0.5);
                Assert.AreEqual(0f, replayCab.CruiseControl.SelectedMaxAccelerationPercent);

                Simulation afterRelease = await ReplayAsync(released).ConfigureAwait(false);
                Assert.AreEqual(releasedForce, afterRelease.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                Assert.IsFalse((await afterRelease.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).MaxForceIncreasing);
                afterRelease.PlayerLocomotive.CruiseControl.HasIndependentThrottleDynamicBrakeLever = true;
                afterRelease.PlayerLocomotive.HandleLiveThrottleKey(true, true, () => Assert.Fail("A locked press must not claim playback."));
                Assert.IsTrue(afterRelease.Log.ReplayOwnsInput);

                Simulation afterDecrease = await ReplayAsync(lowered).ConfigureAwait(false);
                Assert.AreEqual(100f, afterDecrease.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                Assert.IsFalse((await afterDecrease.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).MaxForceDecreasing);
                Assert.AreEqual(0f, afterDecrease.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(0f, afterDecrease.PlayerLocomotive.Train.MUThrottlePercent);

                Simulation recovered = await ReplayAsync(held).ConfigureAwait(false);
                (string branchJournal, string branchBaseline) = RetainedPair(directory.FullName, "branch");
                Guid branchSession = Guid.NewGuid();
                int takeovers = 0;
                recovered.PlayerLocomotive.HandleRecoveryThrottlePress(true, () =>
                {
                    takeovers++;
                    recording = recovered.Log.BranchRecoveredCommandJournalAsync(branchJournal, branchBaseline, branchSession, token).GetAwaiter().GetResult();
                });
                Assert.AreEqual(1, takeovers);
                Assert.IsFalse(recovered.Log.ReplayOwnsInput);
                Guid branchMarker = Guid.NewGuid();
                Assert.IsTrue(recovered.Log.CaptureJournalSaveMarker(branchMarker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;
                Simulation branch = await CommandLog.ReplayCommandJournalToMarkerAsync([(branchJournal, branchBaseline)], branchMarker, branchSession, 1,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(branch, token).ConfigureAwait(false);
                Assert.IsTrue((await branch.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).MaxForceIncreasing);

                Guid Mark()
                {
                    Guid checkpoint = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(checkpoint));
                    return checkpoint;
                }

                async Task<Simulation> ReplayAsync(Guid marker)
                {
                    Simulation simulator = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker, session, 1,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, token).ConfigureAwait(false);
                    return simulator;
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
        [DataRow(false)]
        [DataRow(true)]
        public async Task CruiseCabThrottleReplaysAutoForceSelectionAsync(bool movesThrottle)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottleReplaysAutoForceSelectionAsync), [movesThrottle], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-force-throttle-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, $$"""

                    ORTSCruiseControl (
                        MaxForcePercentUnits ( 1 )
                        StartInAutoMode ( 1 )
                        UseThrottleAsForceSelector ( 1 )
                        UseThrottleAsSpeedSelector ( 1 )
                        ThrottleNeutralPosition ( 1 )
                        UseThrottleInCombinedControl ( {{(movesThrottle ? 0 : 1)}} )
                    )
                    """, string.Empty, token).ConfigureAwait(false);
                Guid session = Guid.NewGuid();
                live.PlayerLocomotive.CruiseControl.SpeedRegulatorMaxForceStartIncrease();
                AssertState(live, 0, 0, 0);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(StartRecordingAsync).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(root.BaselinePath));
                live.PlayerLocomotive.CruiseControl.SpeedRegulatorMaxForceStopIncrease();
                recording = await StartRecordingAsync().ConfigureAwait(false);
                Select(0.255f);
                float handle = movesThrottle ? 0.255f : 0;
                AssertState(live, 26, handle, 0);
                live.PlayerLocomotive.StopThrottleIncrease();
                Guid immediate = Mark();
                live.Update(0.125);
                float mu = movesThrottle ? 25.5f : 0;
                AssertState(live, 26, handle, mu);
                Guid updated = Mark();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording,
                    successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                if (!movesThrottle)
                    live.Log.SetCruiseCabThrottle(live.PlayerLocomotive, 0, false, () => Assert.Fail("A matching handle position must remain a no-op."));
                // The uncoupled cab must request a nonzero position that native rounding converts to zero force.
                Select(movesThrottle ? 0 : 0.004f);
                live.Update(0.125);
                AssertState(live, 0, 0, 0);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Select(0.4f);
                Guid final = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                AssertState(await ReplayAsync(immediate, 1).ConfigureAwait(false), 26, handle, 0);
                AssertState(await ReplayAsync(updated, 1).ConfigureAwait(false), 26, handle, mu);
                foreach (int segment in new[] { 1, 2 })
                    AssertState(await ReplayAsync(final, segment).ConfigureAwait(false), 40, movesThrottle ? 0.4f : 0, 0);

                Simulation wrong = await StageAsync(immediate, 1).ConfigureAwait(false);
                wrong.PlayerLocomotive.CruiseControl.UseThrottleInCombinedControl = movesThrottle;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(wrong, token)).ConfigureAwait(false);
                AssertState(wrong, 0, 0, 0);

                Task<CommandJournalRecording> StartRecordingAsync() => live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token);

                void Select(float value) => live.Log.SetCruiseCabThrottle(live.PlayerLocomotive, value, false, () => { });

                Guid Mark()
                {
                    Guid checkpoint = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(checkpoint));
                    return checkpoint;
                }

                Task<Simulation> StageAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, session, segment,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);

                async Task<Simulation> ReplayAsync(Guid marker, int segment)
                {
                    Simulation simulator = await StageAsync(marker, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, token).ConfigureAwait(false);
                    return simulator;
                }

                static void AssertState(Simulation simulator, float force, float handle, float mu)
                {
                    MSTSLocomotive cab = simulator.PlayerLocomotive;
                    Assert.AreEqual(SpeedRegulatorMode.Auto, cab.CruiseControl.SpeedRegulatorMode);
                    Assert.AreEqual(0f, cab.CruiseControl.SelectedSpeedMpS);
                    Assert.AreEqual(force, cab.CruiseControl.SelectedMaxAccelerationPercent);
                    Assert.AreEqual(handle, cab.ThrottleController.CurrentValue);
                    Assert.AreEqual(mu, cab.Train.MUThrottlePercent, 0.0001f);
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
        [DataRow(false)]
        [DataRow(true)]
        public async Task CruiseCabThrottleReplaysAutoSpeedSelectionAsync(bool mph)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottleReplaysAutoSpeedSelectionAsync), [mph], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-speed-throttle-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, $$"""

                    ORTSCruiseControl (
                        MaxForcePercentUnits ( 1 )
                        StartInAutoMode ( 1 )
                        UseThrottleAsSpeedSelector ( 1 )
                        SpeedIsMph ( {{(mph ? 1 : 0)}} )
                    )
                    """, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive cab = live.PlayerLocomotive;
                Assert.AreEqual(SpeedRegulatorMode.Auto, cab.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(0f, cab.CruiseControl.SelectedMaxAccelerationPercent);
                Guid session = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Guid before = Mark();
                live.Log.SetCruiseCabThrottle(cab, 0.25f, false, () => { });
                float units = (float)Math.Round(Speed.MeterPerSecond.ToKpH(cab.MaxSpeedMpS) * 0.25f);
                float expected = (float)(mph ? Speed.MeterPerSecond.FromMpH(units) : Speed.MeterPerSecond.FromKpH(units));
                Assert.AreEqual(expected, cab.CruiseControl.SelectedSpeedMpS);
                Guid selected = Mark();
                live.Update(0.125);
                Assert.AreEqual(0f, cab.ThrottleController.CurrentValue);
                Assert.AreEqual(0f, cab.Train.MUThrottlePercent);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.SetCruiseCabThrottle(cab, 0, false, () => Assert.Fail("Matching the native throttle position must not request takeover."));
                Assert.AreEqual(expected, cab.CruiseControl.SelectedSpeedMpS);
                live.Log.SetCruiseCabThrottle(cab, 0.5f, false, () => { });
                float nextUnits = (float)Math.Round(Speed.MeterPerSecond.ToKpH(cab.MaxSpeedMpS) * 0.5f);
                float nextExpected = (float)(mph ? Speed.MeterPerSecond.FromMpH(nextUnits) : Speed.MeterPerSecond.FromKpH(nextUnits));
                live.Update(0.125);
                Assert.AreEqual(nextExpected, cab.CruiseControl.SelectedSpeedMpS);
                Guid changed = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                Simulation origin = await ReplayAsync(before, 1).ConfigureAwait(false);
                Assert.AreEqual(0f, origin.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Simulation replay = await ReplayAsync(selected, 1).ConfigureAwait(false);
                Assert.AreEqual(origin.ClockTime, replay.ClockTime);
                Assert.AreEqual(SpeedRegulatorMode.Auto, replay.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(expected, replay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                foreach (int segment in new[] { 1, 2 })
                {
                    Simulation updated = await ReplayAsync(changed, segment).ConfigureAwait(false);
                    Assert.AreEqual(nextExpected, updated.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                    Assert.AreEqual(0f, updated.PlayerLocomotive.ThrottleController.CurrentValue);
                    Assert.AreEqual(0f, updated.PlayerLocomotive.Train.MUThrottlePercent);
                }

                Simulation wrong = await StageAsync(selected, 1).ConfigureAwait(false);
                wrong.PlayerLocomotive.CruiseControl.SelectedSpeedMpS = 1;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(wrong, token)).ConfigureAwait(false);
                Assert.AreEqual(1f, wrong.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

                Simulation matchingHandle = await StageAsync(selected, 1).ConfigureAwait(false);
                matchingHandle.PlayerLocomotive.ThrottleController.SetValue(0.25f);
                Assert.AreEqual(0.25f, matchingHandle.PlayerLocomotive.GetCabThrottleInputPosition(false));
                Assert.AreEqual(0.25f, matchingHandle.PlayerLocomotive.ThrottleController.CurrentValue);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(matchingHandle, token)).ConfigureAwait(false);
                Assert.AreEqual(0f, matchingHandle.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

                Guid Mark()
                {
                    Guid checkpoint = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(checkpoint));
                    return checkpoint;
                }

                Task<Simulation> StageAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, session, segment,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);

                async Task<Simulation> ReplayAsync(Guid marker, int segment)
                {
                    Simulation simulator = await StageAsync(marker, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, token).ConfigureAwait(false);
                    return simulator;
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
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task CruiseCabThrottleReplaysTransitionAndNextUpdateAsync(bool combinedHandle, bool transitionOnly)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottleReplaysTransitionAndNextUpdateAsync), [combinedHandle, transitionOnly], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-throttle-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """

                    ORTSCruiseControl (
                        MaxForcePercentUnits ( 1 )
                        UseThrottleAsSpeedSelector ( 1 )
                        UseThrottleInCombinedControl ( 1 )
                        DisableCruiseControlOnThrottleAndZeroForce ( 1 )
                        ZeroSelectedSpeedWhenPassingToThrottleMode ( 1 )
                    )
                    """, combinedHandle ? "Combined_Control ( 0 1 0.5 throttle train )" : string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Auto;
                locomotive.CruiseControl.SelectedSpeedMpS = 8;
                locomotive.CruiseControl.DynamicBrakePriority = true;
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                float origin = locomotive.GetCabThrottleInputPosition(combinedHandle);
                Assert.AreEqual(combinedHandle ? 0.5f : 0f, origin);
                if (combinedHandle)
                    Assert.IsLessThan(origin, locomotive.GetCombinedHandleValue(true));
                int takeovers = 0;
                live.Log.SetCruiseCabThrottle(locomotive, float.NaN, combinedHandle, () => takeovers++);
                Assert.AreEqual(0, takeovers);
                Assert.AreEqual(SpeedRegulatorMode.Auto, locomotive.CruiseControl.SpeedRegulatorMode);
                Guid before = Mark();
                float firstPosition = transitionOnly ? origin : 0.25f;
                live.Log.SetCruiseCabThrottle(locomotive, firstPosition, combinedHandle, () => takeovers++);
                float expectedThrottle = transitionOnly ? 0 : combinedHandle ? 0.5f : 0.25f;
                Assert.AreEqual(1, takeovers);
                AssertManualTraction(locomotive, expectedThrottle);
                Guid changed = Mark();
                live.Log.SetCruiseCabThrottle(locomotive, firstPosition, combinedHandle, () => takeovers++);
                Assert.AreEqual(1, takeovers);
                live.Log.SetCruiseCabThrottle(locomotive, combinedHandle ? 0.125f : 0.75f, combinedHandle, () => takeovers++);
                Assert.AreEqual(2, takeovers);
                live.Update(0.125);
                AssertManualTraction(locomotive, 0.75f);
                float liveMuThrottle = locomotive.Train.MUThrottlePercent;
                float liveSpeed = locomotive.SpeedMpS;
                Guid advanced = Mark();
                string standalonePath = Path.Combine(directory.FullName, "standalone" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(standalonePath, new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = StartupSelections(live),
                        Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(locomotive.Train), PlayerLocomotiveIndex = 0 },
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                    },
                }, token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation beforeReplay = await Replay(before).ConfigureAwait(false);
                Assert.AreEqual(SpeedRegulatorMode.Auto, beforeReplay.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(8f, beforeReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.IsTrue(beforeReplay.PlayerLocomotive.CruiseControl.DynamicBrakePriority);
                Assert.AreEqual(0f, beforeReplay.PlayerLocomotive.ThrottleController.CurrentValue);
                Simulation changedReplay = await Replay(changed).ConfigureAwait(false);
                AssertManualTraction(changedReplay.PlayerLocomotive, expectedThrottle);
                Assert.AreEqual(beforeReplay.ClockTime, changedReplay.ClockTime);
                foreach (int startSegment in new[] { 1, 2 })
                {
                    Simulation advancedReplay = await Replay(advanced, startSegment).ConfigureAwait(false);
                    AssertManualTraction(advancedReplay.PlayerLocomotive, 0.75f);
                    Assert.AreEqual(liveMuThrottle, advancedReplay.PlayerLocomotive.Train.MUThrottlePercent);
                    Assert.AreEqual(liveSpeed, advancedReplay.PlayerLocomotive.SpeedMpS);
                }

                Simulation mismatched = await Stage(changed, 2).ConfigureAwait(false);
                mismatched.PlayerLocomotive.CruiseControl.SelectedSpeedMpS = 9;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, token)).ConfigureAwait(false);
                Assert.AreEqual(SpeedRegulatorMode.Auto, mismatched.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(9f, mismatched.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(0f, mismatched.PlayerLocomotive.ThrottleController.CurrentValue);

                if (combinedHandle && !transitionOnly)
                {
                    Simulation changedSplit = await Stage(changed, 2).ConfigureAwait(false);
                    changedSplit.PlayerLocomotive.CombinedControlSplitPosition = 0.4f;
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changedSplit, token)).ConfigureAwait(false);
                    Assert.AreEqual(SpeedRegulatorMode.Auto, changedSplit.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                    Assert.AreEqual(0f, changedSplit.PlayerLocomotive.ThrottleController.CurrentValue);
                }

                GameSaveState saved = await GameSaveFile.ReadAsync(standalonePath, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.Payload.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                AssertManualTraction(resumed.PlayerLocomotive, 0.75f);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> Stage(Guid marker, int startSegment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, startSegment,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);

                async Task<Simulation> Replay(Guid marker, int startSegment = 1)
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
        public async Task CruiseCabThrottlePreservesForceAndRefusesUnsettledHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottlePreservesForceAndRefusesUnsettledHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-handoff-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """

                    ORTSCruiseControl ( MaxForceSteps ( 8 ) )
                    """, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.ThrottleController.AddNotch(0.5f);
                locomotive.ThrottleController.AddNotch(1f);
                locomotive.ThrottleController.SetValue(1f);
                locomotive.CruiseControl.SelectedMaxAccelerationPercent = 25;
                Assert.AreEqual(25f, locomotive.CruiseControl.SelectedMaxAccelerationPercent);

                locomotive.CruiseControl.TrainBrakePriority = true;
                int takeovers = 0;
                live.Log.SetCruiseCabThrottle(locomotive, 1.1f, false, () => takeovers++);
                Assert.AreEqual(0, takeovers);
                locomotive.CruiseControl.TrainBrakePriority = false;

                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    live.Log.SetCruiseCabThrottle(locomotive, 0.75f, false, () => takeovers++);
                    Assert.AreEqual(1, takeovers);
                    Assert.AreEqual(0.5f, locomotive.ThrottleController.CurrentValue);
                    Assert.AreEqual(0.75f, locomotive.ThrottleController.IntermediateValue);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.IsFalse(File.Exists(successor.JournalPath));
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root], marker, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(25f, replay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                    Assert.AreEqual(0.5f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                    Assert.AreEqual(0.75f, replay.PlayerLocomotive.ThrottleController.IntermediateValue);
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        private static void AssertManualTraction(MSTSLocomotive locomotive, float expectedThrottle)
        {
            Assert.AreEqual(SpeedRegulatorMode.Manual, locomotive.CruiseControl.SpeedRegulatorMode);
            Assert.AreEqual(0f, locomotive.CruiseControl.SelectedSpeedMpS);
            Assert.AreEqual(0f, locomotive.CruiseControl.SelectedMaxAccelerationPercent);
            Assert.IsFalse(locomotive.CruiseControl.DynamicBrakePriority);
            Assert.IsFalse(locomotive.CruiseControl.SkipThrottleDisplay);
            Assert.AreEqual(expectedThrottle, locomotive.ThrottleController.CurrentValue);
            Assert.AreEqual(expectedThrottle, locomotive.ThrottleController.IntermediateValue);
            Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.CurrentValue);
        }
    }
}