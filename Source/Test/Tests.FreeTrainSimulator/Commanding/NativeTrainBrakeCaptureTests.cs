using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Scripting.Api;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task AnalogTrainBrakeReplaysNativePercentageAtExactMarkersAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AnalogTrainBrakeReplaysNativePercentageAtExactMarkersAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-percent-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                CreateRefillViewer(live, out Viewer viewer).RegisterUserCommandHandling();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(60));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                Guid before = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(before));
                Assert.AreEqual(0.6f, live.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(105));
                Guid after = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(after));
                float maximum = live.PlayerLocomotive.TrainBrakeController.MaximumValue;
                Assert.AreEqual(maximum, live.PlayerLocomotive.TrainBrakeController.CurrentValue);
                live.Update(0.125);
                float pressure = live.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI;
                Guid advanced = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(advanced));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    Assert.AreEqual(0.6f, (await ReplayAsync(before, segment).ConfigureAwait(false)).TrainBrakeController.CurrentValue, 0.001f);
                    Assert.AreEqual(maximum, (await ReplayAsync(after, segment).ConfigureAwait(false)).TrainBrakeController.CurrentValue);
                    Assert.AreEqual(pressure, (await ReplayAsync(advanced, segment).ConfigureAwait(false)).BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                }

                async Task<MSTSLocomotive> ReplayAsync(Guid marker, int segment)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    return playback.PlayerLocomotive;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task AnalogTrainBrakeReplaysRateSensitiveEmergencyValveFromColdCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AnalogTrainBrakeReplaysRateSensitiveEmergencyValveFromColdCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-rate-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, TractionSwitchDevice.None, false, false, 3, null,
                    "ORTSEmergencyValveActuationRate ( 0.1 )").ConfigureAwait(false);
                CreateRefillViewer(live, out Viewer viewer).RegisterUserCommandHandling();
                MSTSLocomotive lead = live.PlayerLocomotive;
                live.Update(0.125);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                BrakeSystemSaveState charged = await lead.BrakeSystem.Snapshot().ConfigureAwait(false);
                Assert.AreNotEqual(ValveState.Emergency, charged.TripleValveState);
                TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(105));
                live.Update(0.25);
                BrakeSystemSaveState applied = await lead.BrakeSystem.Snapshot().ConfigureAwait(false);
                Assert.AreEqual(ValveState.Emergency, applied.TripleValveState,
                    $"Pipe {charged.BrakeLine1Pressure} → {applied.BrakeLine1Pressure}, aux {charged.AuxReservoirPressure}, previous {charged.PreviousAirBrakePipePressure}");
                Assert.IsGreaterThan(charged.AirCylinderPressure.Value, applied.AirCylinderPressure.Value);
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    CarManager.LoadedCars.Remove(lead.WagFilePath);
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    BrakeSystemSaveState restored = await playback.PlayerLocomotive.BrakeSystem.Snapshot().ConfigureAwait(false);
                    Assert.AreEqual(applied.TripleValveState, restored.TripleValveState);
                    Assert.AreEqual(applied.BrakeLine1Pressure, restored.BrakeLine1Pressure, 0.001f);
                    Assert.AreEqual(applied.AirCylinderPressure.Value, restored.AirCylinderPressure.Value, 0.001f);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task JournalReplaysAndResumesNativeBrakeHoldAcrossCommitsAsync(bool increase)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(JournalReplaysAndResumesNativeBrakeHoldAcrossCommitsAsync), new object[] { increase }, TestContext).ConfigureAwait(false))
                return;

            string path = $"brake-journal-{Guid.NewGuid():N}.bin";
            string recoveryPath = Path.ChangeExtension(path, ".recovery");
            string latestPath = Path.ChangeExtension(path, ".latest.recovery");
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                float initial = increase ? 0.2f : 0.8f;
                locomotive.SetTrainBrakeValue(initial);
                Guid baseline = Guid.NewGuid();
                long headerLength;
                double firstClock;
                double finalClock;
                string pathName = live.PathName;
                TrainBrakeCaptureState atFirstCommit;
                TrainBrakeCaptureState atSecondCommit;
                TrainBrakeCaptureState atFinalCommit;
                using (CheckpointJournalStream stream = new CheckpointJournalStream(path))
                {
                    Func<FileStream, Guid, Guid, CancellationToken, Task> start = JournalOperation<Func<FileStream, Guid, Guid, CancellationToken, Task>>(live.Log, "StartBrakeJournalAsync");
                    Func<CancellationToken, Task> commit = JournalOperation<Func<CancellationToken, Task>>(live.Log, "CommitBrakeJournalAsync");
                    await start(stream, Guid.NewGuid(), baseline, TestContext.CancellationToken).ConfigureAwait(false);
                    headerLength = stream.Length;
                    if (increase)
                        locomotive.StartTrainBrakeIncrease(null);
                    else
                        locomotive.StartTrainBrakeDecrease(0, true);
                    live.Update(0.125);
                    firstClock = live.ClockTime;
                    atFirstCommit = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
                    Func<string, CancellationToken, Task> checkpoint = JournalOperation<Func<string, CancellationToken, Task>>(live.Log, "CommitBrakeJournalCheckpointAsync");
                    stream.FailNextDiskFlush = true;
                    await Assert.ThrowsExactlyAsync<IOException>(() => checkpoint(latestPath, TestContext.CancellationToken)).ConfigureAwait(false);
                    Assert.IsFalse(File.Exists(latestPath), "The recovery artifact cannot precede journal flush acknowledgment.");
                    await checkpoint(latestPath, TestContext.CancellationToken).ConfigureAwait(false);
                    File.Copy(latestPath, recoveryPath);

                    // Both commits share a clock; the direct input belongs only to the second one.
                    float direct = increase ? 0.55f : 0.65f;
                    locomotive.SetTrainBrakeValue(direct);
                    atSecondCommit = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<OperationCanceledException>(async () => await checkpoint(latestPath, new CancellationToken(true)).ConfigureAwait(false)).ConfigureAwait(false);
                    Assert.AreSequenceEqual(await File.ReadAllBytesAsync(recoveryPath, TestContext.CancellationToken).ConfigureAwait(false), await File.ReadAllBytesAsync(latestPath, TestContext.CancellationToken).ConfigureAwait(false), "A canceled checkpoint leaves the prior artifact intact.");
                    long acknowledgedLength;
                    using (FileStream previousRecovery = File.Open(latestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        _ = await Assert.ThrowsExactlyAsync<UnauthorizedAccessException>(() => checkpoint(latestPath, TestContext.CancellationToken)).ConfigureAwait(false);
                        acknowledgedLength = stream.Length;
                    }
                    Assert.AreSequenceEqual(await File.ReadAllBytesAsync(recoveryPath, TestContext.CancellationToken).ConfigureAwait(false), await File.ReadAllBytesAsync(latestPath, TestContext.CancellationToken).ConfigureAwait(false), "A failed replacement leaves the prior checkpoint intact.");
                    live.Update(0.125);
                    await checkpoint(latestPath, TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(acknowledgedLength, stream.Length, "Retrying publication must not append the acknowledged batch again.");
                    if (increase)
                        locomotive.StopTrainBrakeIncrease();
                    else
                        locomotive.StopTrainBrakeDecrease();
                    finalClock = live.ClockTime;
                    atFinalCommit = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
                    await commit(TestContext.CancellationToken).ConfigureAwait(false);
                    live.Log.MarkReplayHistoryUnavailable();
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => commit(TestContext.CancellationToken)).ConfigureAwait(false);
                    JournalOperation<Action>(live.Log, "StopBrakeJournal")();
                }

                Simulation replay = await CreateExploreAsync().ConfigureAwait(false);
                MSTSLocomotive replayLocomotive = replay.PlayerLocomotive;
                replayLocomotive.SetTrainBrakeValue(initial);
                replay.Log.ReplayHistory.Clear();
                Func<string, Guid, CancellationToken, Task<bool>> load = JournalOperation<Func<string, Guid, CancellationToken, Task<bool>>>(replay.Log, "LoadBrakeJournalAsync");
                Func<bool> beginNext = JournalOperation<Func<bool>>(replay.Log, "BeginNextBrakeJournalBatch");
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => load(path, Guid.NewGuid(), TestContext.CancellationToken)).ConfigureAwait(false);
                Assert.IsFalse(await load(path, baseline, TestContext.CancellationToken).ConfigureAwait(false), "The recorded file has no incomplete tail.");

                Assert.IsTrue(beginNext());
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                Assert.AreEqual(firstClock, replay.ClockTime, "Excess requested time cannot cross the commit boundary.");
                TrainBrakeCaptureState recoveredHold = await CaptureBrakeAsync(replayLocomotive).ConfigureAwait(false);
                AssertBrakeMotion(atFirstCommit.Current.Motion, recoveredHold.Current.Motion);
                Assert.IsTrue(recoveredHold.Started.Header.ReplayOrigin);
                Guid interaction = recoveredHold.Started.Header.InteractionId;
                replay.Update(1);
                Assert.AreEqual(firstClock, replay.ClockTime, "Between commits even an update cannot consume later time.");

                Assert.IsTrue(beginNext());
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                Assert.AreEqual(firstClock, replay.ClockTime);
                AssertBrakeMotion(atSecondCommit.Current.Motion, (await CaptureBrakeAsync(replayLocomotive).ConfigureAwait(false)).Current.Motion);

                Assert.IsTrue(beginNext());
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                Assert.AreEqual(finalClock, replay.ClockTime);
                TrainBrakeCaptureState recoveredStop = await CaptureBrakeAsync(replayLocomotive).ConfigureAwait(false);
                AssertBrakeMotion(atFinalCommit.Current.Motion, recoveredStop.Current.Motion);
                Assert.IsNull(recoveredStop.Started);
                Assert.AreEqual(interaction, recoveredStop.Completed.Header.InteractionId, "The second commit must not start another interaction.");
                Assert.AreEqual(ContinuousInteractionEndReason.Stopped, recoveredStop.Completed.Header.EndReason);
                Assert.IsFalse(beginNext());
                Assert.IsEmpty(replay.Log.ReplayHistory, "Journal application does not create a completed-hold projection or a direct-value duplicate.");
                replay.Log.TakeOverReplay();

                replay = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, TestContext.CancellationToken).ConfigureAwait(false);
                replay.GamePaused = false;
                Func<string, string, CancellationToken, Task<bool>> resume = JournalOperation<Func<string, string, CancellationToken, Task<bool>>>(replay.Log, "ResumeBrakeJournalAsync");
                Task<bool> ResumeAsync() => resume(path, recoveryPath, TestContext.CancellationToken);
                byte[] artifact = await File.ReadAllBytesAsync(recoveryPath, TestContext.CancellationToken).ConfigureAwait(false);
                await File.WriteAllBytesAsync(recoveryPath, artifact.AsMemory(0, artifact.Length - 1), TestContext.CancellationToken).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(ResumeAsync).ConfigureAwait(false);
                Assert.IsNull(replay.PlayerLocomotive, "A torn artifact must be rejected before native restore.");
                await File.WriteAllBytesAsync(recoveryPath, artifact, TestContext.CancellationToken).ConfigureAwait(false);
                byte[] journal = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                await File.WriteAllBytesAsync(path, journal.AsMemory(0, (int)headerLength + 3), TestContext.CancellationToken).ConfigureAwait(false);
                InvalidDataException missingBatch = await Assert.ThrowsExactlyAsync<InvalidDataException>(ResumeAsync).ConfigureAwait(false);
                Assert.Contains("committed batch", missingBatch.Message);
                Assert.IsFalse(replay.Log.ReplayOwnsInput, "An incomplete checkpoint batch must not claim ownership.");
                Assert.IsNull(replay.PlayerLocomotive, "Journal validation runs before native restore.");
                await File.WriteAllBytesAsync(path, journal, TestContext.CancellationToken).ConfigureAwait(false);

                Assert.IsFalse(await ResumeAsync().ConfigureAwait(false));
                MSTSLocomotive restoredLocomotive = replay.PlayerLocomotive;
                Assert.AreEqual(pathName, replay.PathName);
                Assert.AreEqual(firstClock, replay.ClockTime);
                beginNext = JournalOperation<Func<bool>>(replay.Log, "BeginNextBrakeJournalBatch");
                Assert.IsTrue(replay.Log.ReplayOwnsInput);
                TrainBrakeCaptureState resumed = await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false);
                Assert.IsTrue(resumed.Started.Header.ReplayOrigin);
                Assert.AreEqual(atFirstCommit.Started.Header.InteractionId, resumed.Started.Header.InteractionId);
                Assert.AreEqual(atFirstCommit.Started.Header.StartClock, resumed.Started.Header.StartClock);
                AssertBrakeMotion(atFirstCommit.Current.Motion, resumed.Current.Motion);
                replay.Update(1);
                Assert.AreEqual(firstClock, replay.ClockTime);
                AssertBrakeMotion(atFirstCommit.Current.Motion, (await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false)).Current.Motion);

                Assert.IsTrue(beginNext());
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                Assert.AreEqual(firstClock, replay.ClockTime, "The first resumed batch is the same-clock suffix, not the skipped prefix.");
                TrainBrakeCaptureState afterDirect = await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false);
                AssertBrakeMotion(atSecondCommit.Current.Motion, afterDirect.Current.Motion);
                Assert.AreSame(resumed.Started, afterDirect.Started, "Suffix playback must not reissue the start.");

                if (increase)
                {
                    Assert.IsTrue(beginNext());
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                    Assert.AreEqual(finalClock, replay.ClockTime);
                    TrainBrakeCaptureState afterStop = await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false);
                    AssertBrakeMotion(atFinalCommit.Current.Motion, afterStop.Current.Motion);
                    Assert.AreEqual(resumed.Started.Header.InteractionId, afterStop.Completed.Header.InteractionId);
                    Assert.AreEqual(ContinuousInteractionEndReason.Stopped, afterStop.Completed.Header.EndReason);
                    Assert.IsFalse(beginNext());
                }
                else
                {
                    replay.Log.TakeOverReplay();
                    TrainBrakeCaptureState afterTakeover = await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false);
                    Assert.IsFalse(replay.Log.ReplayOwnsInput);
                    Assert.IsNull(afterTakeover.Started);
                    Assert.AreEqual(0f, afterTakeover.Current.Motion.Direction);
                    Assert.AreEqual(resumed.Started.Header.InteractionId, afterTakeover.Completed.Header.InteractionId);
                    Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, afterTakeover.Completed.Header.EndReason);
                    replay.Update(0.25);
                    Assert.AreSame(afterTakeover.Completed, (await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false)).Completed);
                }
                Assert.IsEmpty(replay.Log.ReplayHistory);
            }
            finally
            {
                File.Delete(path);
                File.Delete(recoveryPath);
                File.Delete(latestPath);
            }
        }

        private static T JournalOperation<T>(CommandLog log, string name) where T : Delegate =>
            typeof(CommandLog).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<T>(log);

        private sealed class CheckpointJournalStream : FileStream
        {
            internal bool FailNextDiskFlush { get; set; }

            internal CheckpointJournalStream(string path)
                : base(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous)
            {
            }

            public override void Flush(bool flushToDisk)
            {
                if (flushToDisk && FailNextDiskFlush)
                {
                    FailNextDiskFlush = false;
                    throw new IOException("Journal disk flush interrupted.");
                }
                base.Flush(flushToDisk);
            }
        }

        [TestMethod]
        public async Task HeldBrakeCaptureSamplesOnlyAtCheckpointsAndKeepsBoundedSlotsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(HeldBrakeCaptureSamplesOnlyAtCheckpointsAndKeepsBoundedSlotsAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState first = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreEqual(ContinuousInteractionPhase.Started, first.Started.Header.Phase);
            Assert.AreEqual(ContinuousInteractionPhase.Progress, first.Current.Header.Phase);
            Assert.IsNull(first.Completed);
            double startClock = first.Started.Header.StartClock;
            for (int index = 0; index < 1000; index++)
                simulator.Update(0.001);
            TrainBrakeCaptureState later = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreSame(first.Started, later.Started);
            Assert.AreEqual(startClock, later.Current.Header.StartClock);
            Assert.IsGreaterThan(first.Current.Header.CaptureClock, later.Current.Header.CaptureClock);
            Assert.IsNull(later.Completed, "A held controller at its limit is not automatically stopped.");
            Assert.IsEmpty(simulator.Log.ReplayHistory, "Passive capture is not an executable projection.");
            FieldInfo active = typeof(ScriptedBrakeController).GetField("trainBrakeStarted", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.AreSame(first.Started, active.GetValue(locomotive.TrainBrakeController));
            locomotive.StopTrainBrakeIncrease();
            TrainBrakeCaptureState ended = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(ended.Started);
            Assert.AreEqual(first.Started.Header.InteractionId, ended.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.Stopped, ended.Completed.Header.EndReason);
            Assert.AreEqual(0f, ended.Completed.Motion.Direction);
            TrainBrakeInteractionObservation terminal = ended.Completed;
            locomotive.StopTrainBrakeDecrease();
            Assert.AreSame(terminal, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Completed);
        }

        [TestMethod]
        public async Task RepeatedEffectiveStartsKeepIdentityButReplacementClosesTheOriginalAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RepeatedEffectiveStartsKeepIdentityButReplacementClosesTheOriginalAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState original = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            simulator.Update(0.01);
            locomotive.StartTrainBrakeIncrease(2);
            locomotive.TrainBrakeController.StartIncrease();
            TrainBrakeCaptureState repeated = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreSame(original.Started, repeated.Started);
            Assert.AreEqual(2f, repeated.Current.Motion.Target);
            Assert.AreNotEqual(original.Started.Header.StartClock, locomotive.TrainBrakeController.CommandStartTime);
            Assert.IsNull(repeated.Completed);

            locomotive.StartTrainBrakeDecrease(0, true);
            TrainBrakeCaptureState replacement = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreNotEqual(original.Started.Header.InteractionId, replacement.Started.Header.InteractionId);
            Assert.AreEqual(original.Started.Header.InteractionId, replacement.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.Replaced, replacement.Completed.Header.EndReason);
            Assert.AreEqual(1f, replacement.Completed.Motion.Direction, "Replacement is not proof of physical stop.");
            Assert.IsTrue(replacement.Current.Motion.ToZero);
            locomotive.TrainBrakeController.StartDecrease();
            Assert.AreSame(replacement.Started, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Started);
            locomotive.StartTrainBrakeDecrease(0, false);
            TrainBrakeCaptureState changedMode = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreNotEqual(replacement.Started.Header.InteractionId, changedMode.Started.Header.InteractionId);
            Assert.IsFalse(changedMode.Current.Motion.ToZero);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task AutomaticAndExplicitBrakeCompletionAreCapturedOnceAsync(bool automatic)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AutomaticAndExplicitBrakeCompletionAreCapturedOnceAsync), new object[] { automatic }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(automatic ? 0.2f : 2);
            TrainBrakeCaptureState started = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            if (automatic)
            {
                for (int index = 0; index < 100; index++)
                    simulator.Update(0.01);
            }
            else
            {
                locomotive.StopTrainBrakeDecrease();
            }
            TrainBrakeCaptureState ended = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(ended.Started);
            Assert.AreEqual(started.Started.Header.InteractionId, ended.Completed.Header.InteractionId);
            Assert.AreEqual(automatic ? ContinuousInteractionEndReason.TargetReached : ContinuousInteractionEndReason.Stopped, ended.Completed.Header.EndReason);
            Assert.AreEqual(0f, ended.Current.Motion.Direction);
            locomotive.StopTrainBrakeIncrease();
            Assert.AreSame(ended.Completed, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Completed);
        }

        [TestMethod]
        public async Task DirectInputWithinALocalHoldPreservesNativeMovementAndIdentityAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DirectInputWithinALocalHoldPreservesNativeMovementAndIdentityAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState started = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            locomotive.SetTrainBrakeValue(0.35f);
            simulator.Log.TakeOverReplay();
            TrainBrakeCaptureState overwritten = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.AreSame(started.Started, overwritten.Started);
            Assert.AreEqual(1f, overwritten.Current.Motion.Direction);
            Assert.AreEqual(0.35f, overwritten.Current.Motion.IntermediateValue, 1e-6f);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
            Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.ReplayHistory[0]);
            simulator.Update(0.01);
            Assert.IsGreaterThan(overwritten.Current.Motion.IntermediateValue,
                (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Current.Motion.IntermediateValue);
        }

        [TestMethod]
        [DataRow(true, 0.8f, false)]
        [DataRow(false, 0.2f, false)]
        [DataRow(false, 0f, true)]
        [DataRow(true, 2f, false)]
        public async Task SerializedNativeTrainRestoreResumesBrakeHandleWithoutRepeatingStartAsync(bool increase, float target, bool toZero)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SerializedNativeTrainRestoreResumesBrakeHandleWithoutRepeatingStartAsync), new object[] { increase, target, toZero }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.SetTrainBrakeValue(increase ? 0.35f : 0.8f);
            if (increase)
                locomotive.StartTrainBrakeIncrease(target);
            else
                locomotive.StartTrainBrakeDecrease(target, toZero);
            simulator.Update(0.007);
            simulator.Log.ReplayHistory.Clear();
            TrainBrakeCaptureState atSave = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Train train = locomotive.Train;
            TrainSaveState snapshot = await train.Snapshot().ConfigureAwait(false);
            TrainSaveState decoded = MemoryPackSerializer.Deserialize<TrainSaveState>(MemoryPackSerializer.Serialize(snapshot));
            for (int index = 0; index < 5; index++)
                simulator.Update(0.01);
            TrainBrakeCaptureState expected = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);

            if (increase)
                locomotive.StopTrainBrakeIncrease();
            else
                locomotive.StopTrainBrakeDecrease();

            TrainBrakeCaptureState expectedAfterRelease = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            simulator.Log.ReplayHistory.Clear();

            Train restoredTrain = new Train(train.Number);
            await restoredTrain.Restore(decoded).ConfigureAwait(false);
            Assert.HasCount(1, restoredTrain.Cars);
            simulator.Trains.Remove(train);
            simulator.Trains.Add(restoredTrain);
            typeof(Simulation).GetProperty(nameof(Simulation.OriginalPlayerTrain)).SetValue(simulator, restoredTrain);
            simulator.PlayerLocomotive = (MSTSLocomotive)restoredTrain.Cars[0];
            simulator.ClockTime = atSave.Current.Header.CaptureClock;
            MSTSLocomotive restoredLocomotive = simulator.PlayerLocomotive;
            TrainBrakeCaptureState restored = await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false);
            AssertBrakeMotion(atSave.Current.Motion, restored.Current.Motion);
            Assert.AreEqual(atSave.Started.Header.InteractionId, restored.Started.Header.InteractionId);
            Assert.AreEqual(atSave.Started.Header.StartClock, restored.Started.Header.StartClock);
            Assert.IsNull(typeof(ScriptedBrakeController).GetField("pendingTrainBrakeCapture", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(simulator.PlayerLocomotive.TrainBrakeController));
            Assert.IsEmpty(simulator.Log.ReplayHistory, "Native restoration must not execute or record another Start.");
            for (int index = 0; index < 5; index++)
                simulator.Update(0.01);
            AssertBrakeMotion(expected.Current.Motion, (await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false)).Current.Motion);
            if (increase)
                restoredLocomotive.StopTrainBrakeIncrease();
            else
                restoredLocomotive.StopTrainBrakeDecrease();
            TrainBrakeCaptureState afterRelease = await CaptureBrakeAsync(restoredLocomotive).ConfigureAwait(false);
            AssertBrakeMotion(expectedAfterRelease.Current.Motion, afterRelease.Current.Motion);
            Assert.IsNull(afterRelease.Started);
            Assert.AreEqual(expectedAfterRelease.Completed.Header.InteractionId, afterRelease.Completed.Header.InteractionId);
            Assert.AreEqual(expectedAfterRelease.Completed.Header.EndReason, afterRelease.Completed.Header.EndReason);
            Assert.AreEqual(expectedAfterRelease.Completed.Header.CaptureClock, afterRelease.Completed.Header.CaptureClock);
            Assert.HasCount(1, simulator.Log.ReplayHistory, "Only the release records a manual replay projection.");
            ReplayEntry<TrainBrakeAdjustment> completed = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(simulator.Log.ReplayHistory[0]);
            Assert.AreEqual(atSave.Started.Header.StartClock, completed.ClockTime);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ReplayBrakeOriginSurvivesCutoffAndContinuationButTakeoverStopsOnlyThatMotionAsync(bool continueReplay)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ReplayBrakeOriginSurvivesCutoffAndContinuationButTakeoverStopsOnlyThatMotionAsync), new object[] { continueReplay }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            double clock = simulator.ClockTime;
            simulator.PendingReplayEntries.Add(new ReplayEntry<TrainBrakeAdjustment>(clock, new TrainBrakeAdjustment(true, 2)));
            simulator.PendingReplayEntries.Add(new ReplaySaveMarker(clock + 10, "terminal"));
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(true, 5);
            Assert.AreEqual(ReplayPlaybackState.Cutoff, simulator.Update(6, ReplayWaitMode.Accelerated).Status);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            TrainBrakeCaptureState atCutoff = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsTrue(atCutoff.Started.Header.ReplayOrigin);
            Assert.AreEqual(1f, atCutoff.Current.Motion.Direction);
            if (continueReplay)
            {
                simulator.Log.ContinueReplay();
                simulator.Update(0, ReplayWaitMode.Accelerated);
                Assert.AreSame(atCutoff.Started, (await CaptureBrakeAsync(locomotive).ConfigureAwait(false)).Started);
            }
            simulator.PlayerLocomotive = null;
            int applied = simulator.Log.ReplayHistory.Count;
            simulator.Log.TakeOverReplay();
            TrainBrakeCaptureState ended = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(ended.Started, "Takeover must reach the old controller after selection changes.");
            Assert.AreEqual(0f, ended.Current.Motion.Direction);
            Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, ended.Completed.Header.EndReason);
            Assert.IsTrue(ended.Completed.Header.ReplayOrigin);
            Assert.HasCount(applied, simulator.Log.ReplayHistory);
            Assert.IsEmpty(simulator.PendingReplayEntries);
        }

        [TestMethod]
        public async Task OldControllerSnapshotsClearPreviouslyActiveMovementAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OldControllerSnapshotsClearPreviouslyActiveMovementAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.StartTrainBrakeDecrease(0, true);
            await locomotive.TrainBrakeController.Restore(new ControllerSaveState { CurrentValue = 0.5f }).ConfigureAwait(false);
            TrainBrakeCaptureState restored = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(restored.Started);
            Assert.IsNull(restored.Completed);
            Assert.AreEqual(ContinuousInteractionPhase.Inactive, restored.Current.Header.Phase);
            Assert.AreEqual(0f, restored.Current.Motion.Direction);
            Assert.IsNull(restored.Current.Motion.Target);
            Assert.IsFalse(restored.Current.Motion.ToZero);
            simulator.Update(0.1);
            Assert.AreEqual(0.5f, locomotive.TrainBrakeController.CurrentValue, 1e-6f);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task IncompatibleCaptureFailsBeforeMutatingTheControllerAsync(bool unsupportedScript)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(IncompatibleCaptureFailsBeforeMutatingTheControllerAsync), new object[] { unsupportedScript }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.TrainBrakeController.SetValue(0.5f);
            TrainBrakeCaptureState original = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            TrainBrakeMotionState invalidMotion = new TrainBrakeMotionState(0.2f, 0.2f, 999, 0, 2, false);
            ControllerSaveState invalid = new ControllerSaveState
            {
                CurrentValue = 0.2f,
                TrainBrakeCapture = new TrainBrakeCaptureState(null,
                    new TrainBrakeInteractionObservation(original.Current.Header, invalidMotion), null),
            };
            if (unsupportedScript)
            {
                typeof(ScriptedBrakeController).GetField("script", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(locomotive.TrainBrakeController, new PBL2BrakeController());
                await Assert.ThrowsExactlyAsync<NotSupportedException>(async () => await locomotive.TrainBrakeController.Restore(invalid).ConfigureAwait(false)).ConfigureAwait(false);
            }
            else
            {
                await Assert.ThrowsExactlyAsync<ArgumentException>(async () => await locomotive.TrainBrakeController.Restore(invalid).ConfigureAwait(false)).ConfigureAwait(false);
            }
            Assert.AreEqual(0.5f, locomotive.TrainBrakeController.CurrentValue);
            Assert.IsEmpty(simulator.Log.ReplayHistory);
        }

        [TestMethod]
        public async Task BrakeTargetCompletionAfterReplayEndsRetainsItsOriginalReplayOwnershipAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(BrakeTargetCompletionAfterReplayEndsRetainsItsOriginalReplayOwnershipAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.PendingReplayEntries.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 0.2f)));
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(false, 0);
            Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Update(0, ReplayWaitMode.Accelerated).Status);
            TrainBrakeCaptureState started = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.IsTrue(started.Started.Header.ReplayOrigin);
            simulator.Update(1);
            simulator.Update(0.01);
            TrainBrakeCaptureState completed = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.IsNull(completed.Started);
            Assert.AreEqual(started.Started.Header.InteractionId, completed.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.TargetReached, completed.Completed.Header.EndReason);
            Assert.IsTrue(completed.Completed.Header.ReplayOrigin);
            Assert.HasCount(1, simulator.Log.ReplayHistory);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CancelledRestoredBrakeCannotBeResurrectedByLaterInitializationAsync(bool takeover)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CancelledRestoredBrakeCannotBeResurrectedByLaterInitializationAsync), new object[] { takeover }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.PendingReplayEntries.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            ScriptedBrakeController controller = simulator.PlayerLocomotive.TrainBrakeController;
            ControllerSaveState checkpoint = MemoryPackSerializer.Deserialize<ControllerSaveState>(MemoryPackSerializer.Serialize(await controller.Snapshot().ConfigureAwait(false)));
            await controller.Restore(checkpoint).ConfigureAwait(false);
            if (takeover)
                simulator.Log.TakeOverReplay();
            else
                controller.StopIncrease();
            TrainBrakeCaptureState stopped = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            controller.Initialize();
            TrainBrakeCaptureState initialized = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.IsNull(initialized.Started);
            Assert.AreSame(stopped.Completed, initialized.Completed);
            Assert.AreEqual(takeover ? ContinuousInteractionEndReason.ReplayTakeover : ContinuousInteractionEndReason.Stopped, initialized.Completed.Header.EndReason);
            Assert.AreEqual(0f, initialized.Current.Motion.Direction);
        }

        [TestMethod]
        public async Task EquivalentLocalStartReplacesReplayOwnershipWithoutSuppressingNativeStartAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(EquivalentLocalStartReplacesReplayOwnershipWithoutSuppressingNativeStartAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.PendingReplayEntries.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            TrainBrakeCaptureState replay = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            simulator.PlayerLocomotive.StartTrainBrakeIncrease(2);
            TrainBrakeCaptureState local = await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false);
            Assert.AreNotEqual(replay.Started.Header.InteractionId, local.Started.Header.InteractionId);
            Assert.IsFalse(local.Started.Header.ReplayOrigin);
            Assert.AreEqual(replay.Started.Header.InteractionId, local.Completed.Header.InteractionId);
            Assert.AreEqual(ContinuousInteractionEndReason.Replaced, local.Completed.Header.EndReason);
            Assert.IsTrue(local.Completed.Header.ReplayOrigin);
            Assert.AreEqual(1f, local.Current.Motion.Direction);
            Assert.AreEqual(2f, local.Current.Motion.Target);
            simulator.Log.TakeOverReplay();
            Assert.AreSame(local.Started, (await CaptureBrakeAsync(simulator.PlayerLocomotive).ConfigureAwait(false)).Started);
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task RegisteredLiveInputStopsDeferredReplayBrakeBeforeMutationAsync(bool restoredLog, bool analog)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RegisteredLiveInputStopsDeferredReplayBrakeBeforeMutationAsync), new object[] { restoredLog, analog }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.PendingReplayEntries.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            if (restoredLog)
            {
                ControllerSaveState checkpoint = MemoryPackSerializer.Deserialize<ControllerSaveState>(MemoryPackSerializer.Serialize(await locomotive.TrainBrakeController.Snapshot().ConfigureAwait(false)));
                typeof(Simulation).GetProperty(nameof(Simulation.Log)).SetValue(simulator, new CommandLog(simulator));
                await locomotive.TrainBrakeController.Restore(checkpoint).ConfigureAwait(false);
            }
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            simulator.GamePaused = true;
            Viewer viewer = CreateDrivingViewer(simulator);
            TrainBrakeCaptureState beforeInput = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsTrue(beforeInput.Started.Header.ReplayOrigin);
            if (analog)
                TriggerAnalog(viewer, AnalogUserCommand.TrainBrake, Percentage(60));
            else
                TriggerKey(viewer, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.IsTrue(simulator.GamePaused, "Taking control must retain the independent manual pause.");
            TrainBrakeCaptureState stopped = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsNull(stopped.Started);
            Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, stopped.Completed.Header.EndReason);
            Assert.AreEqual(beforeInput.Started.Header.InteractionId, stopped.Completed.Header.InteractionId);
            Assert.AreEqual(beforeInput.Current.Motion.CurrentValue, stopped.Completed.Motion.CurrentValue, "The old brake interaction must end before the new handle position is applied.");
            Assert.AreEqual(0f, stopped.Current.Motion.Direction);
            if (analog)
                Assert.AreEqual(0.6f, stopped.Current.Motion.CurrentValue, 1e-6f);
            simulator.GamePaused = false;
            simulator.Update(0.1);
            Assert.AreEqual(stopped.Current.Motion.CurrentValue, locomotive.TrainBrakeController.CurrentValue);
            if (!analog)
                Assert.IsGreaterThan(0f, locomotive.ThrottleController.CurrentValue);
        }

        private static async ValueTask<TrainBrakeCaptureState> CaptureBrakeAsync(MSTSLocomotive locomotive)
        {
            return (await locomotive.TrainBrakeController.Snapshot().ConfigureAwait(false)).TrainBrakeCapture;
        }

        private static void AssertBrakeMotion(TrainBrakeMotionState expected, TrainBrakeMotionState actual)
        {
            Assert.AreEqual(expected.CurrentValue, actual.CurrentValue, 1e-6f);
            Assert.AreEqual(expected.IntermediateValue, actual.IntermediateValue, 1e-6f);
            Assert.AreEqual(expected.NotchIndex, actual.NotchIndex);
            Assert.AreEqual(expected.Direction, actual.Direction);
            Assert.AreEqual(expected.Target, actual.Target);
            Assert.AreEqual(expected.ToZero, actual.ToZero);
        }
    }
}