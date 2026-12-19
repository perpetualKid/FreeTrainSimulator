using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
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
        [DataRow(false)]
        [DataRow(true)]
        public async Task CombinedDynamicBrakeReplaysDelayAndCrossSplitAsync(bool notched)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CombinedDynamicBrakeReplaysDelayAndCrossSplitAsync), [notched], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-combined-dynamic-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            (string JournalPath, string BaselinePath) engaged = RetainedPair(directory.FullName, "engaged");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(true, false, notched, false, string.Empty,
                    "Combined_Control ( 0 1 0.5 throttle dynamic )", token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                Assert.AreEqual(0.25f, locomotive.DynamicBrakeDelayS);
                Guid session = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                Assert.IsFalse(locomotive.DynamicBrake);

                int changes = 0;
                Set(0.25f);
                Assert.AreEqual(0.5f, locomotive.ThrottleController.CurrentValue);
                Set(0.75f);
                Assert.AreEqual(0f, locomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
                Set(0.75f);
                double armedAt = live.ClockTime;
                Assert.AreEqual(armedAt, locomotive.DynamicBrakeCommandStartTime);
                Assert.AreEqual(0f, locomotive.DynamicBrakePercent);
                Set(0.875f);
                Assert.AreEqual(3, changes);
                live.Update(0.125);
                string savePath = Path.Combine(directory.FullName, "arming" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(savePath, new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = StartupSelections(live),
                        Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(locomotive.Train), PlayerLocomotiveIndex = 0 },
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                    },
                }, token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Update(0.125);
                Assert.IsFalse(locomotive.DynamicBrake, "The delay boundary is strict.");
                Guid delayBoundary = Mark();
                live.Update(0.125);
                Assert.IsTrue(locomotive.DynamicBrake);
                Set(0.8125f);
                float expectedValue = notched ? 0.5f : 0.625f;
                Assert.AreEqual(expectedValue, locomotive.DynamicBrakeController.CurrentValue);
                Assert.AreEqual(0.625f, locomotive.DynamicBrakeController.IntermediateValue);
                live.Update(0.125);
                Assert.AreEqual(expectedValue * 100, locomotive.DynamicBrakePercent);
                Guid applied = Mark();
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, engaged.JournalPath, engaged.BaselinePath, token).ConfigureAwait(false);
                Set(0.25f);
                Assert.AreEqual(0f, locomotive.DynamicBrakeController.CurrentValue);
                Assert.AreEqual(0f, locomotive.ThrottleController.CurrentValue);
                Set(0.25f);
                Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
                Set(0.25f);
                Assert.AreEqual(6, changes);
                live.Update(0.125);
                Assert.IsFalse(locomotive.DynamicBrake);
                Set(0.25f);
                Assert.AreEqual(0.5f, locomotive.ThrottleController.CurrentValue);
                Guid traction = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation replayDelay = await Stage(delayBoundary, 2).ConfigureAwait(false);
                replayDelay.Log.SetCabCombinedHandle(replayDelay.PlayerLocomotive, 0.875f, replayDelay.Log.TakeOverReplay);
                Assert.IsTrue(replayDelay.Log.ReplayOwnsInput);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replayDelay, token).ConfigureAwait(false);
                Assert.IsFalse(replayDelay.PlayerLocomotive.DynamicBrake);
                Assert.AreEqual(armedAt, replayDelay.PlayerLocomotive.DynamicBrakeCommandStartTime);
                foreach (int start in new[] { 1, 2 })
                {
                    Simulation replayApplied = await Stage(applied, start).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayApplied, token).ConfigureAwait(false);
                    Assert.IsTrue(replayApplied.PlayerLocomotive.DynamicBrake);
                    Assert.AreEqual(expectedValue * 100, replayApplied.PlayerLocomotive.DynamicBrakePercent);
                    Assert.AreEqual(0.625f, replayApplied.PlayerLocomotive.DynamicBrakeController.IntermediateValue);
                }
                foreach (int start in new[] { 1, 2, 3 })
                {
                    Simulation replayTraction = await Stage(traction, start).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayTraction, token).ConfigureAwait(false);
                    Assert.IsFalse(replayTraction.PlayerLocomotive.DynamicBrake);
                    Assert.AreEqual(-1f, replayTraction.PlayerLocomotive.DynamicBrakePercent);
                    Assert.AreEqual(0.5f, replayTraction.PlayerLocomotive.ThrottleController.CurrentValue);
                }

                Simulation changedDelay = await Stage(applied, 2).ConfigureAwait(false);
                changedDelay.PlayerLocomotive.DynamicBrakeDelayS = 0.5f;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changedDelay, token)).ConfigureAwait(false);
                Assert.AreEqual(0f, changedDelay.PlayerLocomotive.DynamicBrakeController.CurrentValue);

                File.Delete(root.JournalPath);
                File.Delete(successor.JournalPath);
                File.Delete(engaged.JournalPath);
                GameSaveState saved = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.Payload.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                Assert.AreEqual(armedAt, resumed.PlayerLocomotive.DynamicBrakeCommandStartTime);
                resumed.Update(0.125);
                Assert.IsFalse(resumed.PlayerLocomotive.DynamicBrake);
                resumed.Update(0.125);
                Assert.IsTrue(resumed.PlayerLocomotive.DynamicBrake);

                void Set(float value) => live.Log.SetCabCombinedHandle(locomotive, value, () => changes++);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> Stage(Guid marker, int start) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor, engaged], marker, session, start,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }
    }
}
