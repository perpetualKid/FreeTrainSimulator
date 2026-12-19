using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RecoveredJournalBranchesAfterReleasedDiscreteThrottleDecreaseAsync(bool holdDecrease)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RecoveredJournalBranchesAfterReleasedDiscreteThrottleDecreaseAsync), [holdDecrease], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-throttle-branch-");
            (string JournalPath, string BaselinePath) source = RetainedPair(directory.FullName, "source");
            (string JournalPath, string BaselinePath) branch = RetainedPair(directory.FullName, "branch");
            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            Simulation recovered = null;
            Simulation reopened = null;
            CommandJournalRecording sourceRecording = null;
            CommandJournalRecording branchRecording = null;
            try
            {
                MSTSNotchController throttle = live.PlayerLocomotive.ThrottleController;
                ControllerSaveState state = await throttle.Snapshot().ConfigureAwait(false);
                state = state with
                {
                    StepSize = 0.1f,
                    NotchStates =
                    [
                        new NotchSaveState { CurrentValue = 0, NotchStateType = ControllerState.Dummy },
                        new NotchSaveState { CurrentValue = 0.5f, NotchStateType = ControllerState.Dummy },
                        new NotchSaveState { CurrentValue = 1, NotchStateType = ControllerState.Dummy },
                    ],
                };
                await throttle.Restore(state).ConfigureAwait(false);
                sourceRecording = await live.Log.StartRecoverableCommandJournalRecordingAsync(source.JournalPath, source.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(live);
                TriggerKey(viewer, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlThrottleIncrease, KeyEventType.KeyReleased);
                TriggerKey(viewer, UserCommand.ControlThrottleDecrease, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlThrottleDecrease, KeyEventType.KeyReleased);
                Assert.AreEqual(0f, throttle.CurrentValue);
                Assert.AreEqual(0.5f, throttle.IntermediateValue);
                Assert.AreEqual(0f, throttle.UpdateValue);
                live.Update(0.25);
                Assert.IsTrue((await sourceRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (recovered, _) = await CommandLog.RecoverCommandJournalAsync([source], 0.125,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                MSTSNotchController recoveredThrottle = recovered.PlayerLocomotive.ThrottleController;
                Assert.AreEqual(0.5f, recoveredThrottle.IntermediateValue);
                if (holdDecrease)
                {
                    // This stock's discrete keyboard path only steps once; exercise the controller's timed path directly.
                    recoveredThrottle.SetValue(0.5f);
                    recoveredThrottle.StartDecrease();
                    recoveredThrottle.Update(0.125);
                    Assert.IsGreaterThan(0f, recoveredThrottle.IntermediateValue);
                    Assert.IsLessThan(0.5f, recoveredThrottle.IntermediateValue);
                    recoveredThrottle.StopDecrease();
                }
                float releasedPosition = recoveredThrottle.IntermediateValue;
                branchRecording = await recovered.Log.BranchRecoveredCommandJournalAsync(branch.JournalPath, branch.BaselinePath,
                    Guid.NewGuid(), token).ConfigureAwait(false);
                recovered.PlayerLocomotive.SetTrainBrakeValue(0.6f);
                Assert.IsTrue((await branchRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                reopened = await RecoverHandoffPairAsync(live, branch.JournalPath, branch.BaselinePath, token).ConfigureAwait(false);
                Assert.AreEqual(0f, reopened.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(releasedPosition, reopened.PlayerLocomotive.ThrottleController.IntermediateValue);
                Assert.AreEqual(0f, reopened.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.IsTrue(PlayHandoffBatch(reopened));
                Assert.AreEqual(0.6f, reopened.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
            }
            finally
            {
                if (branchRecording != null)
                    await branchRecording.StopAsync().ConfigureAwait(false);
                if (sourceRecording != null)
                    await sourceRecording.StopAsync().ConfigureAwait(false);
                reopened?.Stop();
                recovered?.Stop();
                live.Stop();
                directory.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RecoveredCommandJournalBranchesWithoutChangingSourceAsync(bool publicationCollision)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RecoveredCommandJournalBranchesWithoutChangingSourceAsync), [publicationCollision], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = Directory.CreateTempSubdirectory("fts-journal-branch-").FullName;
            (string JournalPath, string BaselinePath) source = RetainedPair(directory, "source");
            (string JournalPath, string BaselinePath) branch = RetainedPair(directory, "branch");
            CommandJournalRecording sourceRecording = null;
            CommandJournalRecording branchRecording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                sourceRecording = await live.Log.StartRecoverableCommandJournalRecordingAsync(source.JournalPath, source.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.StartTrainBrakeIncrease();
                live.Update(0.25);
                live.PlayerLocomotive.SetTrainBrakeValue(0.9f);
                Assert.IsTrue((await sourceRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                byte[] sourceJournal = await File.ReadAllBytesAsync(source.JournalPath, token).ConfigureAwait(false);
                byte[] sourceSnapshot = await File.ReadAllBytesAsync(source.BaselinePath, token).ConfigureAwait(false);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([source], 0.125,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Guid branchSessionId = Guid.NewGuid();
                Task<CommandJournalRecording> StartBranch(string journalPath, string baselinePath, CancellationToken cancellationToken) =>
                    recovered.Log.BranchRecoveredCommandJournalAsync(journalPath, baselinePath, branchSessionId, cancellationToken);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => StartBranch(branch.JournalPath, branch.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(branch.JournalPath));
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                Assert.IsTrue(recovered.Log.ReplayCutoff);
                float cutoffValue = recovered.PlayerLocomotive.TrainBrakeController.CurrentValue;

                if (publicationCollision)
                {
                    await File.WriteAllTextAsync(branch.BaselinePath, "keep", token).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<IOException>(() => StartBranch(branch.JournalPath, branch.BaselinePath, token)).ConfigureAwait(false);
                    Assert.IsFalse(File.Exists(branch.JournalPath));
                    Assert.AreEqual("keep", await File.ReadAllTextAsync(branch.BaselinePath, token).ConfigureAwait(false));
                }
                else
                {
                    branchRecording = await StartBranch(branch.JournalPath, branch.BaselinePath, token).ConfigureAwait(false);
                }

                Assert.IsFalse(recovered.GamePaused);
                Assert.IsFalse(recovered.Log.ReplayOwnsInput);
                recovered.PlayerLocomotive.SetTrainBrakeValue(0.6f);
                Assert.AreEqual(0.6f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                recovered.Update(0.25);
                Assert.AreEqual(0.6f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                if (branchRecording != null)
                {
                    Assert.IsTrue((await branchRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                    int inputCount = 0;
                    Type journalFile = typeof(CommandJournalRecording).Assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalFile", true);
                    Action<object> countInputs = batch =>
                    {
                        object inputs = batch.GetType().GetProperty("Inputs").GetValue(batch);
                        inputCount += ((System.Collections.ICollection)inputs).Count;
                    };
                    await ((Task)journalFile.GetMethod("ScanAsync", BindingFlags.Static | BindingFlags.NonPublic)
                        .Invoke(null, [branch.JournalPath, countInputs, token])).ConfigureAwait(false);
                    Assert.AreEqual(1, inputCount);
                    Simulation branchReplay = await RecoverHandoffPairAsync(live, branch.JournalPath, branch.BaselinePath, token).ConfigureAwait(false);
                    Assert.AreEqual(cutoffValue, branchReplay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                    Assert.IsTrue(PlayHandoffBatch(branchReplay));
                    Assert.AreEqual(0.6f, branchReplay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                    Assert.IsFalse(PlayHandoffBatch(branchReplay));
                }

                Assert.AreSequenceEqual(sourceJournal, await File.ReadAllBytesAsync(source.JournalPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(sourceSnapshot, await File.ReadAllBytesAsync(source.BaselinePath, token).ConfigureAwait(false));
            }
            finally
            {
                if (branchRecording != null)
                    await branchRecording.StopAsync().ConfigureAwait(false);
                if (sourceRecording != null)
                    await sourceRecording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }
    }
}