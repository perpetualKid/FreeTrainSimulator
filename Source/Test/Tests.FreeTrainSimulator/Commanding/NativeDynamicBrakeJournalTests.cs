using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task NotchedDynamicBrakeReplaysExactMarkersAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(NotchedDynamicBrakeReplaysExactMarkersAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-notched-brake-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
            (string JournalPath, string BaselinePath) afterOff = RetainedPair(directory.FullName, "after-off");
            CommandJournalRecording first = null;
            CommandJournalRecording second = null;
            CommandJournalRecording third = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(true, false, true, token).ConfigureAwait(false);
                live.UserSettings.Alerter = true;
                live.UserSettings.AlerterExternal = true;
                live.Log.SetLiveCabOccupancy(false);
                Guid sessionId = Guid.NewGuid();
                first = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                second = await live.Log.HandoffCommandJournalRecordingAsync(first, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                Key(true, true);
                Key(true, false);
                Guid armed = Mark();
                Assert.IsFalse(locomotive.DynamicBrake);
                Assert.AreEqual(0f, locomotive.DynamicBrakePercent);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    second, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(second.RecordingActive);
                Assert.IsFalse(second.RecordingFailed);
                Assert.IsFalse(File.Exists(refused.JournalPath));

                live.Update(0.5);
                Assert.IsTrue(locomotive.DynamicBrake);
                Key(true, true);
                Key(true, false);
                live.Update(0.125);
                Guid applied = Mark();
                Assert.AreEqual(0.25f, locomotive.DynamicBrakeController.CurrentValue);
                Assert.AreEqual(25f, locomotive.DynamicBrakePercent);
                Assert.AreEqual(0f, locomotive.DynamicBrakeController.UpdateValue);
                Key(false, true);
                Key(false, false);
                live.Update(0.125);
                Guid reduced = Mark();
                Assert.AreEqual(0f, locomotive.DynamicBrakeController.CurrentValue);
                Key(false, true);
                Key(false, false);
                live.Update(0.125);
                Assert.IsFalse(locomotive.DynamicBrake);
                Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
                Assert.AreEqual(0.25f, locomotive.DynamicBrakeController.IntermediateValue);
                third = await live.Log.HandoffCommandJournalRecordingAsync(second, afterOff.JournalPath, afterOff.BaselinePath, token).ConfigureAwait(false);
                Guid off = Mark();
                locomotive.SetThrottleValue(0.4f);
                for (int step = 0; step < 32 && !locomotive.TrainControlSystem.VigilanceAlarm; step++)
                    live.Update(0.125);
                Assert.IsTrue(locomotive.TrainControlSystem.VigilanceAlarm);
                Assert.IsGreaterThan(0f, locomotive.ThrottlePercent);
                Guid alarm = Mark();
                Key(true, false);
                ReplayEntry<BrakeHandleRequest> release = Assert.IsInstanceOfType<ReplayEntry<BrakeHandleRequest>>(live.Log.ReplayHistory[^1]);
                Assert.AreEqual(BrakeHandleAction.StopIncrease, release.Payload.Action);
                live.Update(0.125);
                Assert.IsFalse(locomotive.TrainControlSystem.VigilanceAlarm);
                Guid acknowledged = Mark();
                locomotive.SetThrottleValue(0f);
                live.Update(0.125);
                Assert.AreEqual(0f, locomotive.ThrottlePercent);
                Key(true, true);
                Key(true, false);
                live.Update(0.5);
                Key(true, true);
                Key(true, false);
                live.Update(0.125);
                Guid reapplied = Mark();
                Assert.AreEqual(25f, locomotive.DynamicBrakePercent);
                Assert.IsTrue((await third.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                foreach (int segment in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(armed, false, 0, 0, segment).ConfigureAwait(false);
                    await AssertMarkerAsync(applied, true, 0.25f, 25f, segment).ConfigureAwait(false);
                    await AssertMarkerAsync(reduced, true, 0, 0, segment).ConfigureAwait(false);
                }
                foreach (int segment in new[] { 1, 3 })
                {
                    Simulation offReplay = await AssertMarkerAsync(off, false, 0, -1, segment).ConfigureAwait(false);
                    Assert.AreEqual(0.25f, offReplay.PlayerLocomotive.DynamicBrakeController.IntermediateValue);
                    Simulation alarmReplay = await AssertMarkerAsync(alarm, false, 0, -1, segment).ConfigureAwait(false);
                    Assert.IsTrue(alarmReplay.PlayerLocomotive.TrainControlSystem.VigilanceAlarm);
                    Simulation releaseReplay = await AssertMarkerAsync(acknowledged, false, 0, -1, segment).ConfigureAwait(false);
                    Assert.IsFalse(releaseReplay.PlayerLocomotive.TrainControlSystem.VigilanceAlarm);
                    await AssertMarkerAsync(reapplied, true, 0.25f, 25f, segment).ConfigureAwait(false);
                }

                Simulation mismatched = await RestoreMarkerAsync(armed, 2).ConfigureAwait(false);
                mismatched.PlayerLocomotive.DynamicBrakeDelayS = 0.5f;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(async() => await CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.AreEqual(-1f, mismatched.PlayerLocomotive.DynamicBrakePercent);

                void Key(bool increase, bool pressed) => locomotive.HandleLiveDynamicBrakeKey(increase, pressed, () => { });

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> RestoreMarkerAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor, afterOff], marker, sessionId, segment,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token);

                async Task<Simulation> AssertMarkerAsync(Guid marker, bool engaged, float value, float percent, int segment)
                {
                    Simulation replay = await RestoreMarkerAsync(marker, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(engaged, replay.PlayerLocomotive.DynamicBrake);
                    Assert.AreEqual(value, replay.PlayerLocomotive.DynamicBrakeController.CurrentValue);
                    Assert.AreEqual(percent, replay.PlayerLocomotive.DynamicBrakePercent);
                    Assert.AreEqual(0f, replay.PlayerLocomotive.DynamicBrakeController.UpdateValue);
                    return replay;
                }
            }
            finally
            {
                if (third != null)
                    await third.StopAsync().ConfigureAwait(false);
                if (second != null)
                    await second.StopAsync().ConfigureAwait(false);
                if (first != null)
                    await first.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task MultiCarNotchedDynamicBrakeMustBeOffAtJournalBaselineAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MultiCarNotchedDynamicBrakeMustBeOffAtJournalBaselineAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-multi-car-notched-brake-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(true, false, true, true, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                Assert.HasCount(2, locomotive.Train.Cars);
                locomotive.HandleLiveDynamicBrakeKey(true, true, static () => { });
                Assert.IsFalse(locomotive.DynamicBrake);
                Assert.AreEqual(0f, locomotive.DynamicBrakePercent);

                InvalidOperationException refused = await Assert.ThrowsExactlyAsync<InvalidOperationException>(StartRecordingAsync).ConfigureAwait(false);
                Assert.Contains("fully off", refused.Message);
                Assert.IsFalse(File.Exists(root.BaselinePath));
                Assert.IsFalse(File.Exists(root.JournalPath));

                live.Update(0.5);
                locomotive.HandleLiveDynamicBrakeKey(false, true, static () => { });
                live.Update(0.125);
                Assert.IsFalse(locomotive.DynamicBrake);
                Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
                recording = await StartRecordingAsync().ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);

                Task<CommandJournalRecording> StartRecordingAsync() => live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task DynamicBrakeKeyboardRoundTripsThroughReplayAndRecoveryAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DynamicBrakeKeyboardRoundTripsThroughReplayAndRecoveryAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"dynamic-brake-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(true, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                double start = live.ClockTime;
                int acceptedEdges = 0;
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    locomotive.HandleLiveDynamicBrakeKey(false, true, BeforeChange);
                    locomotive.HandleLiveDynamicBrakeKey(true, false, BeforeChange);
                    Assert.AreEqual(0, acceptedEdges);
                    locomotive.HandleLiveDynamicBrakeKey(true, true, BeforeChange);
                    Assert.AreEqual(0f, locomotive.DynamicBrakePercent);
                    Assert.IsFalse(locomotive.DynamicBrake);
                    locomotive.HandleLiveDynamicBrakeKey(true, false, BeforeChange);
                    live.Update(0.5);
                    Assert.IsTrue(locomotive.DynamicBrake);
                    locomotive.HandleLiveDynamicBrakeKey(true, true, BeforeChange);
                    // Fill the normal writer's 256-input batch while the dynamic brake is still held.
                    for (int index = 0; index < 254; index++)
                        locomotive.SetTrainBrakeValue(index % 2 == 0 ? 0.2f : 0.3f);
                    live.Update(0.25);
                    Assert.AreEqual(0.125f, locomotive.DynamicBrakeController.CurrentValue, 0.001f);
                    Assert.AreEqual(1f, locomotive.DynamicBrakeController.UpdateValue);
                    locomotive.HandleLiveDynamicBrakeKey(false, false, BeforeChange);
                    locomotive.HandleLiveDynamicBrakeKey(true, false, BeforeChange);
                    live.Update(0.25);
                    Assert.AreEqual(3, acceptedEdges);
                    Assert.HasCount(257, live.Log.ReplayHistory);
                    Assert.AreEqual(0f, locomotive.DynamicBrakeController.UpdateValue);
                    CommandJournalDrainResult drain = await recording.StopAsync().ConfigureAwait(false);
                    Assert.IsTrue(drain.CompletedCleanly);
                    Assert.AreEqual(1, drain.FinalBatchInputCount, "Only the release remains after the threshold commit.");
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([root], 0.25,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(2).Status);
                Assert.AreEqual(start + 0.75, recovered.ClockTime);
                Assert.AreEqual(0.125f, recovered.PlayerLocomotive.DynamicBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(1f, recovered.PlayerLocomotive.DynamicBrakeController.UpdateValue);
                recovered.Log.TakeOverReplay();
                Assert.AreEqual(0f, recovered.PlayerLocomotive.DynamicBrakeController.UpdateValue);

                string path = Path.Combine(directory, "manual" + FileNameExtensions.ReplayFile);
                await live.Log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);
                Simulation manual = await CreateBrakeJournalExploreAsync(true, token).ConfigureAwait(false);
                await manual.Log.LoadReplayHistoryAsync(path, live.ClockTime, token).ConfigureAwait(false);
                foreach (IReplayEntry entry in manual.Log.ReplayHistory)
                    manual.PendingReplayEntries.Add(entry);
                manual.Log.ReplayHistory.Clear();
                manual.Log.BeginReplay(false, 0);
                ReplayUpdateResult firstUpdate = manual.Update(2);
                Assert.AreEqual(ReplayPlaybackState.Running, firstUpdate.Status);
                Assert.IsTrue(firstUpdate.WorkBudgetPending);
                Assert.AreEqual(ReplayPlaybackState.Complete, manual.Update(0).Status);
                Assert.AreEqual(0.125f, manual.PlayerLocomotive.DynamicBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, manual.PlayerLocomotive.DynamicBrakeController.UpdateValue);

                void BeforeChange() => acceptedEdges++;
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}