using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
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