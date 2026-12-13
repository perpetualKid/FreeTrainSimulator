using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Online.Operations;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Processes;
using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(2.0, 0.0, 0.0, 0.2f, 0.10f, false)]
        [DataRow(0.0, 0.0, 0.0, 0.2f, 0.10f, false)]
        [DataRow(0.875, 0.0, 0.125, 0.35f, 0.25f, false)]
        [DataRow(0.75, 0.0, 0.25, 0.35f, 0.25f, false)]
        [DataRow(0.625, 0.25, 0.375, 0.75f, 0.65f, false)]
        [DataRow(0.125, 0.25, 0.875, 0.85f, 0.80f, true)]
        [DataRow(0.0, 0.25, 1.0, 0.85f, 0.80f, false)]
        public async Task RetainedCommandJournalRecoveryStopsAtAnExclusiveCutoffAsync(double margin, double restoredOffset, double cutoffOffset, float expectedBrake, float expectedThrottle, bool tornTail)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRecoveryStopsAtAnExclusiveCutoffAsync), [margin, restoredOffset, cutoffOffset, expectedBrake, expectedThrottle, tornTail], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-retained-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) next = RetainedPair(directory, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double start = live.ClockTime;
                bool entirelySameClock = margin == 0 && cutoffOffset == 0;
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                live.PlayerLocomotive.SetThrottlePercent(10);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(20);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(25);
                Assert.AreEqual(0.25f, live.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                if (!entirelySameClock)
                    live.Update(0.25);
                live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(55);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(60);
                live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(65);
                if (!entirelySameClock)
                    live.Update(0.5);
                live.PlayerLocomotive.SetTrainBrakeValue(0.85f);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                if (!entirelySameClock)
                    live.Update(0.25);
                if (margin == 0)
                {
                    live.PlayerLocomotive.SetTrainBrakeValue(0.95f);
                    live.PlayerLocomotive.SetThrottlePercentWithSound(95);
                }
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                if (tornTail)
                {
                    using (FileStream stream = File.Open(next.JournalPath, FileMode.Append))
                    {
                        stream.WriteByte(1);
                    }
                }

                (Simulation recovered, bool incomplete) = await CommandLog.RecoverCommandJournalAsync([root, next], margin, (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(tornTail, incomplete);
                Assert.AreEqual(start + restoredOffset, recovered.ClockTime);
                Assert.AreEqual(restoredOffset == 0 ? 0.10f : 0.55f, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(cutoffOffset == 0, recovered.Log.ReplayCutoff);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(5).Status);
                Assert.IsTrue(recovered.Log.ReplayOwnsInput);
                Assert.AreEqual(start + cutoffOffset, recovered.ClockTime);
                Assert.AreEqual(expectedBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(expectedThrottle, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                double pausedGameTime = recovered.GameTime;
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(5).Status);
                Assert.AreEqual(pausedGameTime, recovered.GameTime);
                Assert.AreEqual(expectedBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(expectedThrottle, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        [DataRow(true, true)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        public async Task KeyboardThrottleRecoveryStopsAtExclusiveReleaseAndTakesOverAsync(bool increase, bool recordingEnabled)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(KeyboardThrottleRecoveryStopsAtExclusiveReleaseAndTakesOverAsync), [increase, recordingEnabled], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-throttle-hold-");
            (string JournalPath, string BaselinePath) source = RetainedPair(directory.FullName, "source");
            (string JournalPath, string BaselinePath) branch = RetainedPair(directory.FullName, "branch");
            CommandJournalRecording recording = null;
            CommandJournalRecording continuation = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double start = live.ClockTime;
                live.PlayerLocomotive.SetThrottlePercent(50);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(source.JournalPath, source.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                if (increase)
                {
                    live.PlayerLocomotive.StartThrottleDecrease();
                    live.PlayerLocomotive.StartThrottleIncrease();
                }
                else
                {
                    live.PlayerLocomotive.StartThrottleIncrease();
                    live.PlayerLocomotive.StartThrottleDecrease();
                }
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.25);
                float held = live.PlayerLocomotive.ThrottleController.CurrentValue;
                Assert.IsTrue(increase ? held > 0.5f : held < 0.5f);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, branch.JournalPath, branch.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);

                if (increase)
                    live.PlayerLocomotive.StopThrottleIncrease();
                else
                    live.PlayerLocomotive.StopThrottleDecrease();
                live.Update(0.25);
                Assert.AreEqual(held, live.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation completed, _) = await CommandLog.RecoverCommandJournalAsync([source], 0,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, completed.Update(1).Status);
                Assert.AreEqual(held, completed.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, completed.PlayerLocomotive.ThrottleController.UpdateValue);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([source], 0.25,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                Assert.AreEqual(start + 0.25, recovered.ClockTime);
                Assert.AreEqual(held, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(increase ? 1f : -1f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.AreEqual(0.45f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsEmpty(recovered.Log.ReplayHistory);

                byte[] originalJournal = await File.ReadAllBytesAsync(source.JournalPath, token).ConfigureAwait(false);
                byte[] originalBaseline = await File.ReadAllBytesAsync(source.BaselinePath, token).ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(recovered);
                typeof(Viewer).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(viewer, recovered.UserSettings with { RecoveryRecording = recordingEnabled });
                GameHost game = (GameHost)RuntimeHelpers.GetUninitializedObject(typeof(GameHost));
                // The native fixture did not construct any resources for the framework finalizer to release.
#pragma warning disable CA1816 // Dispose methods should call SuppressFinalize
                GC.SuppressFinalize(game);
#pragma warning restore CA1816 // Dispose methods should call SuppressFinalize
                typeof(Viewer).GetProperty(nameof(Viewer.Game)).SetValue(viewer, game);
                typeof(Viewer).GetMethod("PrepareCommandJournalTakeover", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(viewer, null);
                Assert.IsTrue(recovered.GamePaused);
                viewer.ResumeReplaying();
                Assert.IsTrue(recovered.GamePaused, "Closing the pause menu must not release the recovery cutoff.");
                PropertyInfo shutdown = typeof(GameHost).GetProperty("FinishSessionShutdown", BindingFlags.Instance | BindingFlags.NonPublic);
                UserCommand key = increase ? UserCommand.ControlThrottleIncrease : UserCommand.ControlThrottleDecrease;

                TriggerKey(viewer, key, KeyEventType.KeyReleased);
                Assert.IsTrue(recovered.Log.ReplayCutoff);
                Assert.IsNull(shutdown.GetValue(game));
                Assert.AreEqual(increase ? 1f : -1f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);

                TriggerKey(viewer, key, KeyEventType.KeyPressed);
                Assert.IsFalse(recovered.Log.ReplayCutoff);
                Assert.IsFalse(recovered.GamePaused);
                if (recordingEnabled)
                {
                    Action drain = Assert.IsInstanceOfType<Action>(shutdown.GetValue(game));
                    continuation = Assert.IsInstanceOfType<CommandJournalRecording>(drain.Target.GetType().GetField("recording", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(drain.Target));
                    string branchJournal = Path.Combine(Directory.GetDirectories(RuntimeInfo.RecoveryFolder).Single(), "0001.journal");
                    Assert.IsTrue(File.Exists(branchJournal));
                    Assert.IsTrue(File.Exists(Path.ChangeExtension(branchJournal, ".baseline")));
                }
                else
                {
                    Assert.IsNull(shutdown.GetValue(game));
                    Assert.IsFalse(Directory.Exists(RuntimeInfo.RecoveryFolder));
                }
                Assert.HasCount(1, recovered.Log.ReplayHistory);
                recovered.Update(0.25);
                Assert.IsTrue(increase ? recovered.PlayerLocomotive.ThrottleController.CurrentValue > held : recovered.PlayerLocomotive.ThrottleController.CurrentValue < held);
                if (continuation != null)
                {
                    CommandJournalDrainResult branchDrain = await continuation.StopAsync().ConfigureAwait(false);
                    Assert.IsTrue(branchDrain.CompletedCleanly);
                    Assert.AreEqual(1, branchDrain.FinalBatchInputCount);
                }
                Assert.AreSequenceEqual(originalJournal, await File.ReadAllBytesAsync(source.JournalPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(originalBaseline, await File.ReadAllBytesAsync(source.BaselinePath, token).ConfigureAwait(false));
            }
            finally
            {
                if (continuation != null)
                    await continuation.StopAsync().ConfigureAwait(false);
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ThrottleToZeroRecoveryPreservesTheNativeMovementUntilTakeoverAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ThrottleToZeroRecoveryPreservesTheNativeMovementUntilTakeoverAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-throttle-zero-");
            (string JournalPath, string BaselinePath) source = RetainedPair(directory.FullName, "source");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                live.PlayerLocomotive.SetThrottlePercent(80);
                Viewer viewer = CreateDrivingViewer(live);
                double start = live.ClockTime;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(source.JournalPath, source.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
                Assert.AreEqual(0.8f, live.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f, "The key starts movement rather than jumping to zero.");
                live.Update(0.125);
                float moving = live.PlayerLocomotive.ThrottleController.CurrentValue;
                Assert.AreEqual(0.55f, moving, 0.001f);
                live.Update(0.125);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([source], 0.125,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                Assert.AreEqual(start + 0.125, recovered.ClockTime);
                Assert.AreEqual(moving, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.IsTrue(recovered.PlayerLocomotive.ThrottleController.ToZero);
                Assert.AreEqual(-1f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);

                recovered.Log.TakeOverReplay();
                recovered.Update(0.5);
                Assert.AreEqual(moving, recovered.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, recovered.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.IsEmpty(recovered.Log.ReplayHistory, "Recovery and takeover must not add live replay records.");
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task EngineBrakeJournalRecoversBeforeAndAfterReleaseAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(EngineBrakeJournalRecoversBeforeAndAfterReleaseAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-engine-brake-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "engine-brake");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(true).ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(live);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                float initial = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                TriggerKey(viewer, UserCommand.ControlEngineBrakeIncrease, KeyEventType.KeyPressed);
                live.Update(0.25);
                float held = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                Assert.IsGreaterThan(initial, held);
                double releaseClock = live.ClockTime;
                string replayPath = Path.Combine(directory.FullName, "engine-brake" + FileNameExtensions.ReplayFile);
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(replayPath, releaseClock));
                (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                TriggerKey(viewer, UserCommand.ControlEngineBrakeIncrease, KeyEventType.KeyReleased);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation heldRecovery, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0.25,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, heldRecovery.Update(1).Status);
                Assert.AreEqual(releaseClock, heldRecovery.ClockTime);
                Assert.AreEqual(held, heldRecovery.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(1f, heldRecovery.PlayerLocomotive.EngineBrakeController.UpdateValue);
                heldRecovery.Log.TakeOverReplay();
                heldRecovery.Update(0.25);
                Assert.AreEqual(held, heldRecovery.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, heldRecovery.PlayerLocomotive.EngineBrakeController.UpdateValue);
                Assert.IsEmpty(heldRecovery.Log.ReplayHistory);

                (Simulation releasedRecovery, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0, (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, releasedRecovery.Update(1).Status);
                Assert.AreEqual(held, releasedRecovery.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, releasedRecovery.PlayerLocomotive.EngineBrakeController.UpdateValue);
                Assert.AreEqual(0.45f, releasedRecovery.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                double snapshotClock = live.ClockTime;
                await live.Log.CaptureReplaySave(replayPath, snapshotClock).PublishAsync(token).ConfigureAwait(false);
                Simulation manual = await CreateExploreAsync(true).ConfigureAwait(false);
                await manual.Log.LoadReplayHistoryAsync(replayPath, snapshotClock, token).ConfigureAwait(false);
                foreach (IReplayEntry entry in manual.Log.ReplayHistory)
                    manual.PendingReplayEntries.Add(entry);
                manual.Log.ReplayHistory.Clear();
                manual.Log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Complete, manual.Update(0.5, ReplayWaitMode.Accelerated).Status);
                Assert.AreEqual(held, manual.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, manual.PlayerLocomotive.EngineBrakeController.UpdateValue);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task MixedReverserRecordingRecoversOnBothSidesOfTheSecondStepAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MixedReverserRecordingRecoversOnBothSidesOfTheSecondStepAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-reverser-steps-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "reverser");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(live);
                live.PlayerLocomotive.SetDirection(MidpointDirection.Forward);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                TriggerKey(viewer, UserCommand.ControlReverserForward, KeyEventType.KeyPressed);
                Assert.IsEmpty(live.Log.ReplayHistory, "An end-position press is not a recorded step.");
                TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
                Assert.AreEqual(MidpointDirection.N, live.PlayerLocomotive.Direction);
                live.Update(0.125);
                double secondStepClock = live.ClockTime;
                TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
                Assert.AreEqual(MidpointDirection.Reverse, live.PlayerLocomotive.Direction);
                live.PlayerLocomotive.SetThrottlePercentWithSound(40);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.125);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation before, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0.125,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, before.Update(1).Status);
                Assert.AreEqual(secondStepClock, before.ClockTime);
                Assert.AreEqual(MidpointDirection.N, before.PlayerLocomotive.Direction);
                Assert.AreEqual(0f, before.PlayerLocomotive.ThrottleController.CurrentValue);

                (Simulation after, _) = await CommandLog.RecoverCommandJournalAsync([pair], 0,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, after.Update(1).Status);
                Assert.AreEqual(MidpointDirection.Reverse, after.PlayerLocomotive.Direction);
                Assert.AreEqual(0.4f, after.PlayerLocomotive.ThrottleController.CurrentValue, 0.001f);
                Assert.AreEqual(0.45f, after.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsEmpty(after.Log.ReplayHistory);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ManualReplayRoundTripsMixedAnalogThrottleAndBrakeAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManualReplayRoundTripsMixedAnalogThrottleAndBrakeAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mixed-manual-replay-");
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double clock = live.ClockTime;
                MidpointDirection initialDirection = live.PlayerLocomotive.Direction;
                bool forward = initialDirection != MidpointDirection.Forward;
                MidpointDirection expectedDirection = initialDirection == MidpointDirection.N ? MidpointDirection.Forward : MidpointDirection.N;
                Assert.IsTrue(live.PlayerLocomotive.TryHandleRecordedReverserKey(forward, () => { }));
                Assert.AreEqual(expectedDirection, live.PlayerLocomotive.Direction);
                live.PlayerLocomotive.SetThrottlePercentWithSound(30);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.PlayerLocomotive.StartThrottleIncrease();
                live.PlayerLocomotive.StopThrottleIncrease();
                live.PlayerLocomotive.SetThrottlePercentWithSound(60);
                string path = Path.Combine(directory.FullName, "mixed" + FileNameExtensions.ReplayFile);
                live.PlayerLocomotive.ThrottleToZero();
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(path, clock));
                live.Update(0.5);
                live.Update(0.125);
                Assert.AreEqual(0f, live.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(0f, live.PlayerLocomotive.ThrottleController.UpdateValue);
                double snapshotClock = live.ClockTime;
                PendingReplaySave pending = live.Log.CaptureReplaySave(path, snapshotClock);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                await pending.PublishAsync(token).ConfigureAwait(false);

                Simulation replay = await CreateExploreAsync().ConfigureAwait(false);
                await replay.Log.LoadReplayHistoryAsync(path, snapshotClock, token).ConfigureAwait(false);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.HasCount(8, replay.Log.ReplayHistory);
                Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(replay.Log.ReplayHistory[2]);
                foreach (IReplayEntry entry in replay.Log.ReplayHistory)
                    replay.PendingReplayEntries.Add(entry);
                replay.Log.ReplayHistory.Clear();
                replay.Log.BeginReplay(false, 0);
                replay.Update(0.5, ReplayWaitMode.Accelerated);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0.125, ReplayWaitMode.Accelerated).Status);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.UpdateValue);
                Assert.AreEqual(0.45f, replay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(expectedDirection, replay.PlayerLocomotive.Direction);
                Assert.HasCount(8, replay.Log.ReplayHistory, "Playback must not capture duplicate live inputs.");
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ScenarioSimulatorFactoryPreparesUnstartedExploreAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ScenarioSimulatorFactoryPreparesUnstartedExploreAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            ProfileSelectionsModel selections = StartupSelections(live);
            ContentModel content = await ((ContentModel)null).Setup([(live.RouteModel.Parent.Name, live.RouteModel.Parent.ContentPath)], TestContext.CancellationToken).ConfigureAwait(false);
            await ContentModelConverter.ConvertContent(content, true, TestContext.CancellationToken).ConfigureAwait(false);
            Simulation prepared = await ScenarioSimulatorFactory.CreateAsync(live.UserSettings, selections, TestContext.CancellationToken).ConfigureAwait(false);

            Assert.AreEqual(live.RouteModel.Id, prepared.RouteModel.Id);
            Assert.AreEqual(live.PlayerPath.Id, prepared.PlayerPath.Id);
            Assert.AreEqual(0, prepared.GameTime);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [CICondition(ConditionMode.Exclude, IgnoreMessage = "The fresh-process verifier smoke test runs only in local development.")]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task SimulatorVerifierRecoversDisposableJournalInFreshProcessesAsync(bool includeThrottle)
        {
            string configuredExecutable = Environment.GetEnvironmentVariable("FTS_VERIFIER_EXECUTABLE");
            DirectoryInfo testOutput = new FileInfo(typeof(NativeReplaySchedulerTests).Assembly.Location).Directory;
            // Locate the sibling build from the test assembly, not the worker's working directory.
            string executable = string.IsNullOrWhiteSpace(configuredExecutable)
                ? Path.GetFullPath(Path.Combine(testOutput.FullName, @"..\..\..\..\..\SimulatorVerifier\bin", testOutput.Parent.Name, testOutput.Name, "SimulatorVerifier.exe"))
                : Path.GetFullPath(configuredExecutable);
            Assert.IsTrue(File.Exists(executable), $"SimulatorVerifier was not found at '{executable}'. Build FreeTrainSimulator.slnx in the test configuration or set FTS_VERIFIER_EXECUTABLE to a compatible build.");

            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SimulatorVerifierRecoversDisposableJournalInFreshProcessesAsync), [includeThrottle], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
            Guid sessionId = Guid.NewGuid();
            string sessionRoot = Path.Combine(dataRoot, "Recovery", sessionId.ToString("N"));
            string tornSession = Path.Combine(sessionRoot, "torn");
            Directory.CreateDirectory(sessionRoot);
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                ContentModel content = await ((ContentModel)null).Setup([(live.RouteModel.Parent.Name, live.RouteModel.Parent.ContentPath)], token).ConfigureAwait(false);
                await ContentModelConverter.ConvertContent(content, true, token).ConfigureAwait(false);

                string profileName = "VerifierSmoke" + Guid.NewGuid().ToString("N");
                ProfileModel profile = new ProfileModel(profileName);
                await profile.CreateWithoutActivating(token).ConfigureAwait(false);
                ProfileUserSettingsModel settings = live.UserSettings with
                {
                    Id = profileName,
                    Name = profileName,
                    LogFilePath = Path.Combine(dataRoot, "Logs"),
                };
                await profile.UpdateSettingsModel(settings, token).ConfigureAwait(false);
                string profileFolder = Path.Combine(ModelFileResolver<ProfileModel>.FolderPath(null), profileName);
                Assert.IsTrue(Directory.Exists(profileFolder), $"Profile was not persisted at '{profileFolder}'.");

                (string JournalPath, string BaselinePath) root = RetainedPair(sessionRoot, "0001");
                (string JournalPath, string BaselinePath) tip = RetainedPair(sessionRoot, "0002");
                double start = live.ClockTime;
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                string checkpointPath = Path.Combine(dataRoot, $"Pinned {sessionId:N}{FileNameExtensions.SaveFile}");
                CommandJournalDrainResult drainResult;
                try
                {
                    live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                    if (includeThrottle)
                        live.PlayerLocomotive.SetThrottlePercentWithSound(25);
                    live.Update(0.25);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                    if (includeThrottle)
                        live.PlayerLocomotive.SetThrottlePercentWithSound(55);
                    recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                    live.Update(0.5);
                    GameSaveState checkpoint = new GameSaveState
                    {
                        Path = live.PathName,
                        InitialLocation = live.InitialLocation,
                        ProfileSelections = selections,
                        SimulatorSaveState = await live.Snapshot().ConfigureAwait(false),
                        ViewerSaveState = new ViewerSaveState
                        {
                            PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                            PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                        },
                    };
                    await GameSaveFile.PublishNewAsync(checkpointPath, checkpoint, token).ConfigureAwait(false);
                    await GameSaveFile.PublishTimelineLinkAsync(checkpointPath, sessionId, token).ConfigureAwait(false);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.85f);
                    if (includeThrottle)
                        live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                    live.Update(0.25);
                }
                finally
                {
                    drainResult = await recording.StopAsync().ConfigureAwait(false);
                }
                Assert.IsTrue(drainResult.CompletedCleanly);

                ILookup<Guid, string> checkpoints = await SaveTimelineCatalog.DiscoverAsync(dataRoot,
                    RecoveryCatalog.DiscoverCandidates(Path.Combine(dataRoot, "Recovery")), token).ConfigureAwait(false);
                Assert.AreEqual(checkpointPath, checkpoints[sessionId].Single());

                Directory.CreateDirectory(tornSession);

                foreach (string source in Directory.EnumerateFiles(sessionRoot))
                    File.Copy(source, Path.Combine(tornSession, Path.GetFileName(source)));

                await File.AppendAllTextAsync(Path.Combine(tornSession, "0002.journal"), "x", token).ConfigureAwait(false);

                string[] inputs = Directory.EnumerateFiles(sessionRoot, "*", SearchOption.AllDirectories).ToArray();
                Dictionary<string, byte[]> hashes = new Dictionary<string, byte[]>(inputs.Length);
                foreach (string file in inputs)
                    hashes.Add(file, SHA256.HashData(await File.ReadAllBytesAsync(file, token).ConfigureAwait(false)));

                VerifierProcessResult exactHandoff = await RunVerifierAsync(executable, dataRoot, sessionRoot, sessionId.ToString("N"), 0.75, start + 0.25, 0.35, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(exactHandoff, 0, start + 0.25, 0.35, false, 0.75, []);

                double expectedClock = start + 0.875;
                VerifierProcessResult match = await RunVerifierAsync(executable, dataRoot, sessionRoot, sessionId.ToString("N"), 0.125, expectedClock, 0.85, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(match, 0, expectedClock, 0.85, false, 0.125, []);

                VerifierProcessResult mismatch = await RunVerifierAsync(executable, dataRoot, sessionRoot, ".", 0.125, expectedClock, 0.75, false, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(mismatch, 1, expectedClock, 0.85, false, 0.125, ["brake"]);

                VerifierProcessResult multipleMismatches = await RunVerifierAsync(executable, dataRoot, sessionRoot, ".", 0.125, expectedClock + 1, 0.75, true, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(multipleMismatches, 1, expectedClock, 0.85, false, 0.125, ["cutoffClock", "brake", "tornTail"]);

                VerifierProcessResult torn = await RunVerifierAsync(executable, dataRoot, sessionRoot, Path.GetRelativePath(sessionRoot, tornSession), 0.125, expectedClock, 0.85, true, profileName, token).ConfigureAwait(false);
                AssertVerifierResult(torn, 0, expectedClock, 0.85, true, 0.125, []);

                string relativeDataRoot = Path.GetRelativePath(sessionRoot, dataRoot);
                VerifierProcessResult inspected = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", sessionId.ToString("N"), "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                AssertVerifierResult(inspected, 0, start, 0.2, false, 10, null);

                GameSaveState pinned = await GameSaveState.FromFile<GameSaveState>(checkpoints[sessionId].Single(), token).ConfigureAwait(false);
                Simulation resumed = await RestoreExploreSaveAsync(settings, pinned, token).ConfigureAwait(false);
                Assert.AreEqual(start + 0.75, resumed.ClockTime, 1e-6, "Pinned Resume must not apply the journal rewind.");
                Assert.AreEqual(0.75f, resumed.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f,
                    "Pinned Resume must not apply the later journal input.");

                VerifierProcessResult inspectedTorn = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", "torn", "--margin", "0.125", "--profile", profileName, "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                AssertVerifierResult(inspectedTorn, 0, expectedClock, 0.85, true, 0.125, null);

                VerifierProcessResult shortenedId = await RunVerifierProcessAsync(executable, sessionRoot,
                    ["inspect-journal", sessionId.ToString("N")[..30], "--data-root", relativeDataRoot, "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(3, shortenedId.ExitCode, shortenedId.StandardOutput);
                using (JsonDocument document = JsonDocument.Parse(shortenedId.StandardOutput))
                {
                    JsonElement result = document.RootElement;
                    Assert.AreEqual("fts-verify/journal-v1", result.GetProperty("schema").GetString());
                    Assert.AreEqual("error", result.GetProperty("outcome").GetString());
                    Assert.AreEqual(3, result.GetProperty("exitCode").GetInt32());
                    Assert.Contains("full 32 hexadecimal characters", result.GetProperty("message").GetString());
                    AssertDiagnostics(result, 10, null);
                }

                VerifierProcessResult invalidArguments = await RunVerifierProcessAsync(executable, sessionRoot, ["verify-journal", ".", "--expect-clock", "0", "--expect-brake", "0", "--expect-torn-tail", "false", "--json"], token).ConfigureAwait(false);
                Assert.AreEqual(2, invalidArguments.ExitCode, invalidArguments.StandardOutput);
                Assert.AreEqual(string.Empty, invalidArguments.StandardError);
                using (JsonDocument document = JsonDocument.Parse(invalidArguments.StandardOutput))
                {
                    JsonElement result = document.RootElement;
                    Assert.AreEqual("fts-verify/cli-v1", result.GetProperty("schema").GetString());
                    Assert.AreEqual("invalid-arguments", result.GetProperty("outcome").GetString());
                    Assert.AreEqual(2, result.GetProperty("exitCode").GetInt32());
                    Assert.IsFalse(result.TryGetProperty("diagnostics", out _));
                }

                foreach (string file in inputs)
                    Assert.AreSequenceEqual(hashes[file], SHA256.HashData(await File.ReadAllBytesAsync(file, token).ConfigureAwait(false)), $"Verifier changed '{file}'.");

                await VerifySaveComparisonAsync(executable, dataRoot, sessionRoot, profileName, live, selections, token).ConfigureAwait(false);
            }
            finally
            {
                if (Directory.Exists(sessionRoot))
                    Directory.Delete(sessionRoot, true);
            }
        }

        [TestMethod]
        public async Task RetainedCommandJournalRecoveryRejectsInvalidChainBeforeInitializationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRecoveryRejectsInvalidChainBeforeInitializationAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-retained-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) middle = RetainedPair(directory, "middle");
            (string JournalPath, string BaselinePath) tip = RetainedPair(directory, "tip");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, middle.JournalPath, middle.BaselinePath, token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertInvalidAsync([middle, tip]).ConfigureAwait(false);
                await AssertInvalidAsync([root, tip]).ConfigureAwait(false);
                await AssertInvalidAsync([root, (middle.JournalPath, tip.BaselinePath), tip]).ConfigureAwait(false);

                byte[] original = await File.ReadAllBytesAsync(root.JournalPath, token).ConfigureAwait(false);
                using (FileStream stream = File.Open(root.JournalPath, FileMode.Append))
                {
                    stream.WriteByte(1);
                }
                await AssertInvalidAsync([root, middle, tip]).ConfigureAwait(false);

                // Keep the root header and clock valid, but remove the committed batch referenced by the middle segment.
                int headerLength = BinaryPrimitives.ReadInt32LittleEndian(original);
                const int frameOverhead = 2 * sizeof(int) + System.Security.Cryptography.SHA256.HashSizeInBytes;
                using (FileStream stream = File.Open(root.JournalPath, FileMode.Open, FileAccess.Write))
                {
                    stream.SetLength(headerLength + frameOverhead);
                }
                await AssertInvalidAsync([root, middle]).ConfigureAwait(false);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }

            Task AssertInvalidAsync((string JournalPath, string BaselinePath)[] pairs) => Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                CommandLog.RecoverCommandJournalAsync(pairs, 0, (_, _) => throw new AssertFailedException("Invalid chains must not initialize a simulator."), token));
        }

        [TestMethod]
        public async Task RetainedCommandJournalReadsLegacyInputsAndRejectsUnknownTagsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalReadsLegacyInputsAndRejectsUnknownTagsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            (string JournalPath, string BaselinePath) pair = ($"brake-kind-{Guid.NewGuid():N}.journal", null);
            pair.BaselinePath = Path.ChangeExtension(pair.JournalPath, ".baseline");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double start = live.ClockTime;
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                byte[] tagged = await File.ReadAllBytesAsync(pair.JournalPath, token).ConfigureAwait(false);
                const int prefixBytes = 2 * sizeof(int);
                const int batchHeaderBytes = 2 * sizeof(long) + sizeof(double) + sizeof(int);
                int batch = prefixBytes + BinaryPrimitives.ReadInt32LittleEndian(tagged) + SHA256.HashSizeInBytes;
                int payload = batch + prefixBytes;
                int inputLength = payload + batchHeaderBytes;
                int tag = inputLength + sizeof(int);
                int batchLength = BinaryPrimitives.ReadInt32LittleEndian(tagged.AsSpan(batch));
                int taggedLength = -BinaryPrimitives.ReadInt32LittleEndian(tagged.AsSpan(inputLength));
                Assert.IsGreaterThan(1, taggedLength);
                Assert.AreEqual((byte)1, tagged[tag]);

                // Recreate the old framing: positive length and the same concrete MemoryPack payload, without a tag.
                byte[] legacy = new byte[tagged.Length - 1];
                tagged.AsSpan(0, tag).CopyTo(legacy);
                tagged.AsSpan(tag + 1).CopyTo(legacy.AsSpan(tag));
                BinaryPrimitives.WriteInt32LittleEndian(legacy.AsSpan(inputLength), taggedLength - 1);
                SealBatch(legacy, batchLength - 1);
                await File.WriteAllBytesAsync(pair.JournalPath, legacy, token).ConfigureAwait(false);
                (Simulation recovered, bool tornTail) = await CommandLog.RecoverCommandJournalAsync([pair], 0, (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                CommandJournalRecovery.AdvanceToCutoff(recovered, token);
                Assert.IsFalse(tornTail);
                Assert.AreEqual(start + 0.25, recovered.ClockTime);
                Assert.AreEqual(0.35f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                tagged[tag] = byte.MaxValue;
                SealBatch(tagged, batchLength);
                await File.WriteAllBytesAsync(pair.JournalPath, tagged, token).ConfigureAwait(false);
                InvalidDataException error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    CommandLog.RecoverCommandJournalAsync([pair], 10, (_, _) => throw new AssertFailedException("Unknown tags must fail before simulator initialization."), token)).ConfigureAwait(false);
                Assert.Contains("Unknown journal input type", error.Message);

                void SealBatch(byte[] bytes, int length)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(batch), length);
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(batch + sizeof(int)), ~length);
                    _ = SHA256.HashData(bytes.AsSpan(payload, length), bytes.AsSpan(payload + length, SHA256.HashSizeInBytes));
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                File.Delete(pair.JournalPath);
                File.Delete(pair.BaselinePath);
            }
        }

        private static async Task<VerifierProcessResult> RunVerifierAsync(string executable, string dataRoot, string workingDirectory, string journalPathOrSessionId, double margin, double expectedClock, double expectedBrake, bool expectedTornTail, string profileName, CancellationToken cancellationToken)
        {
            return await RunVerifierProcessAsync(executable, workingDirectory,
                ["verify-journal", journalPathOrSessionId,
                "--margin", margin.ToString("R", CultureInfo.InvariantCulture),
                "--expect-clock", expectedClock.ToString("R", CultureInfo.InvariantCulture),
                "--expect-brake", expectedBrake.ToString("R", CultureInfo.InvariantCulture),
                "--expect-torn-tail", expectedTornTail.ToString(), "--profile", profileName,
                "--data-root", Path.GetRelativePath(workingDirectory, dataRoot), "--json"], cancellationToken).ConfigureAwait(false);
        }

        private static async Task VerifySaveComparisonAsync(string executable, string dataRoot, string directory, string profileName,
            Simulation live, ProfileSelectionsModel selections, CancellationToken cancellationToken)
        {
            string savePath = Path.Combine(directory, "snapshot" + FileNameExtensions.SaveFile);
            GameSaveState state = new GameSaveState
            {
                ProfileSelections = selections,
                SimulatorSaveState = new SimulatorSaveState { ClockTime = live.ClockTime },
                PlayerLocation = live.Trains[0].FrontLocation,
                GameTime = live.GameTime,
            };
            await live.Log.CaptureReplaySave(Path.ChangeExtension(savePath, FileNameExtensions.ReplayFile), live.ClockTime).PublishAsync(cancellationToken).ConfigureAwait(false);
            await GameSaveState.ToFile(savePath, state, cancellationToken).ConfigureAwait(false);
            await AssertSaveResultAsync(0, "passed", "Save/replay matched").ConfigureAwait(false);

            state.GameTime = 0;
            await GameSaveState.ToFile(savePath, state, cancellationToken).ConfigureAwait(false);
            await AssertSaveResultAsync(3, "error", "does not match the replay save marker").ConfigureAwait(false);

            await File.WriteAllBytesAsync(savePath, [127, 1, 2], cancellationToken).ConfigureAwait(false);
            await AssertSaveResultAsync(3, "error", "Save comparison failed").ConfigureAwait(false);

            async Task AssertSaveResultAsync(int exitCode, string outcome, string message)
            {
                VerifierProcessResult result = await RunVerifierProcessAsync(executable, directory,
                    ["compare-save", Path.GetFileName(savePath), "--max-distance-m", "1", "--profile", profileName,
                    "--data-root", Path.GetRelativePath(directory, dataRoot), "--json"], cancellationToken).ConfigureAwait(false);
                using (JsonDocument document = JsonDocument.Parse(result.StandardOutput))
                {
                    JsonElement root = document.RootElement;
                    Assert.AreEqual(exitCode, result.ExitCode, result.StandardOutput);
                    Assert.AreEqual(string.Empty, result.StandardError);
                    Assert.AreEqual("fts-verify/save-v1", root.GetProperty("schema").GetString());
                    Assert.IsFalse(root.TryGetProperty("diagnostics", out _));
                    Assert.AreEqual(exitCode, root.GetProperty("exitCode").GetInt32());
                    Assert.AreEqual(outcome, root.GetProperty("outcome").GetString());
                    Assert.Contains(message, root.GetProperty("message").GetString());
                }
            }
        }

        private static async Task<VerifierProcessResult> RunVerifierProcessAsync(string executable, string workingDirectory, string[] arguments, CancellationToken cancellationToken)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo(executable)
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments)
                startInfo.ArgumentList.Add(argument);

            using (Process process = Process.Start(startInfo))
            {
                Assert.IsNotNull(process);
                Task<string> outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                Task<string> errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                try
                {
                    await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                    return new VerifierProcessResult(process.ExitCode,
                        await outputTask.ConfigureAwait(false), await errorTask.ConfigureAwait(false));
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch (InvalidOperationException) when (process.HasExited)
                        {
                        }
                        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
        }

        private static void AssertDiagnostics(JsonElement root, double margin, string[] mismatchedFields)
        {
            JsonElement diagnostics = root.GetProperty("diagnostics");
            Assert.AreEqual(margin, diagnostics.GetProperty("marginSeconds").GetDouble());
            JsonElement fields = diagnostics.GetProperty("mismatchedFields");
            if (mismatchedFields == null)
                Assert.AreEqual(JsonValueKind.Null, fields.ValueKind);
            else
                Assert.AreSequenceEqual(mismatchedFields, fields.EnumerateArray().Select(field => field.GetString()).ToArray());
        }

        private static void AssertVerifierResult(VerifierProcessResult result, int exitCode, double expectedClock,
            double expectedBrake, bool expectedTornTail, double margin, string[] mismatchedFields)
        {
            Assert.AreEqual(exitCode, result.ExitCode, $"stdout: {result.StandardOutput}{Environment.NewLine}stderr: {result.StandardError}");
            Assert.AreEqual(string.Empty, result.StandardError);
            using (JsonDocument document = JsonDocument.Parse(result.StandardOutput))
            {
                JsonElement root = document.RootElement;
                Assert.AreEqual("fts-verify/journal-v1", root.GetProperty("schema").GetString());
                Assert.AreEqual(exitCode, root.GetProperty("exitCode").GetInt32());
                if (mismatchedFields == null)
                {
                    Assert.AreEqual("inspect-journal", root.GetProperty("command").GetString());
                    Assert.AreEqual("inspected", root.GetProperty("outcome").GetString());
                    Assert.AreEqual(JsonValueKind.Null, root.GetProperty("expected").ValueKind);
                }
                else
                {
                    Assert.AreEqual("verify-journal", root.GetProperty("command").GetString());
                    Assert.AreEqual(exitCode == 0 ? "passed" : "mismatch", root.GetProperty("outcome").GetString());
                }
                AssertDiagnostics(root, margin, mismatchedFields);
                JsonElement actual = root.GetProperty("actual");
                Assert.AreEqual(expectedClock, actual.GetProperty("cutoffClock").GetDouble(), 0.000001);
                Assert.AreEqual(expectedBrake, actual.GetProperty("brake").GetDouble(), 0.001);
                Assert.AreEqual(expectedTornTail, actual.GetProperty("tornTail").GetBoolean());
            }
        }

        private static (string JournalPath, string BaselinePath) RetainedPair(string directory, string name) =>
            (Path.Combine(directory, name + ".journal"), Path.Combine(directory, name + ".baseline"));

        private static async Task<Simulation> InitializeRetainedRecoveryAsync(Simulation live, ProfileSelectionsModel selections, CancellationToken cancellationToken)
        {
            Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
            fresh.SetExplore(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(selections.WagonSetId), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
            fresh.GamePaused = false;
            return fresh;
        }

        private sealed class VerifierProcessResult
        {
            public int ExitCode { get; }
            public string StandardOutput { get; }
            public string StandardError { get; }

            public VerifierProcessResult(int exitCode, string standardOutput, string standardError)
            {
                ExitCode = exitCode;
                StandardOutput = standardOutput;
                StandardError = standardError;
            }
        }
    }
}