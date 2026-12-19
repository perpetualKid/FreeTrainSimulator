using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private const int RolloverBatchesPerFile = 32;
        private const double RolloverRecoveryStep = 0.25;

        [TestMethod]
        [Timeout(120000, CooperativeCancellation = true)]
        [DataRow(false, false, 0d)]
        [DataRow(true, false, 0d)]
        [DataRow(false, true, 0d)]
        [DataRow(false, false, 21600d)]
        public async Task ExploreDrawCaptureReplaysFullHistoryBeforeExclusiveCutoffAsync(bool weatherLimited, bool wetSuffix, double routeShift)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreDrawCaptureReplaysFullHistoryBeforeExclusiveCutoffAsync), [weatherLimited, wetSuffix, routeShift], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-f2-recover-anchor-");
            try
            {
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                live.UserSettings.AdvancedAdhesion = false;
                live.InterimCheckpointIntervalSeconds = 600;
                const double step = 0.125;
                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                double anchorClock;
                double? limitationClock = null;
                try
                {
                    live.Log.ShiftRouteClock(routeShift, () => { });
                    if (weatherLimited)
                    {
                        limitationClock = live.ClockTime;
                        live.Log.UpdateLiveExploreWeather(new ElapsedTime(0, 0), _ => live.Weather.FogVisibilityDistance = -5);
                        live.Log.UpdateLiveExploreWeather(new ElapsedTime(0, 0), _ => live.Weather.FogVisibilityDistance = 20000);
                    }
                    live.Update(step);
                    live.Log.SetWiperState(true);
                    anchorClock = live.ClockTime;
                    await CommitRolloverTestMarkerAsync(live, token).ConfigureAwait(false);
                    if (wetSuffix)
                        live.Log.UpdateLiveExploreWeather(new ElapsedTime(0, 0), _ => live.WeatherType = WeatherType.Rain);
                    live.Update(step);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                    live.Update(step);
                    live.Update(step);
                }
                finally
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                string interimPath = pair.JournalPath + ".interim0";
                Assert.IsFalse(File.Exists(interimPath), "Draw capture must not publish an interim shortcut.");
                (Simulation anchored, bool incompleteTail) = await RecoverAsync(step).ConfigureAwait(false);
                Assert.IsFalse(incompleteTail);
                Assert.AreNotEqual(ReplayPlaybackState.Cutoff, anchored.Log.Status);
                await CommandJournalRecovery.AdvanceToCutoffAsync(anchored, token).ConfigureAwait(false);
                Assert.AreEqual(anchorClock + 2 * step, anchored.ClockTime);
                Assert.AreEqual(limitationClock, anchored.Log.JournalWeatherLimitationClock);
                Assert.AreEqual(wetSuffix ? WeatherType.Rain : WeatherType.Clear, anchored.WeatherType);
                Assert.IsTrue(anchored.PlayerLocomotive.Wiper);
                Assert.AreEqual(0.65f, anchored.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                (Simulation atAnchorClock, _) = await RecoverAsync(3 * step).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(atAnchorClock, token).ConfigureAwait(false);
                Assert.AreEqual(anchorClock, atAnchorClock.ClockTime);
                Assert.IsFalse(atAnchorClock.PlayerLocomotive.Wiper, "The same-clock F2 anchor includes an input at the exclusive cutoff.");

                Task<(Simulation Simulator, bool IncompleteTail)> RecoverAsync(double margin) => CommandLog.RecoverCommandJournalAsync([pair], margin,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token);
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(0.0)]
        [DataRow(36000.0)]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task ExploreInterimCheckpointReplaysAndFallsBackAsync(double routeShift)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreInterimCheckpointReplaysAndFallsBackAsync), [routeShift], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-interim-");
            try
            {
                Simulation live = await CreateExploreActivityAsync().ConfigureAwait(false);
                const double step = RolloverRecoveryStep;
                live.UserSettings.AdvancedAdhesion = false;
                live.UserSettings.ActivityRandomizationLevel = 0;
                live.UserSettings.WeatherRandomizationLevel = 0;
                live.InterimCheckpointIntervalSeconds = step;
                live.PlayerLocomotive.SetDirection(MidpointDirection.N);
                Guid session = Guid.NewGuid();
                Guid firstBatchMarker = Guid.NewGuid();
                Guid destination = Guid.NewGuid();
                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    session, Guid.NewGuid(), StartupSelections(live) with { ActivityType = ActivityType.ExploreActivity }, token).ConfigureAwait(false);
                try
                {
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(firstBatchMarker));
                    live.Log.ShiftRouteClock(routeShift, static () => { });
                    live.Update(step);
                    await WaitForSlotAsync(0).ConfigureAwait(false);
                    live.Update(step);
                    await WaitForSlotAsync(1).ConfigureAwait(false);
                    live.InterimCheckpointIntervalSeconds = 0;
                    live.Log.SetPlayerReverserPosition(live.PlayerLocomotive, MidpointDirection.Forward, static () => { });
                    Assert.AreEqual(MidpointDirection.Forward, live.PlayerLocomotive.Direction);
                    await CommitRolloverTestMarkerAsync(live, token).ConfigureAwait(false);
                    live.Log.SetWiperState(true);
                    live.Update(step);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(destination));
                    live.Log.SetWiperState(false);
                }
                finally
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                ImmutableArray<(string JournalPath, string BaselinePath)> pairs = [pair];
                Simulation origin = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, destination, session, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(origin, token).ConfigureAwait(false);
                (Simulation replay, int? segment, long? batch, long frames, long spool) = await ReplayAsync().ConfigureAwait(false);
                Assert.AreEqual(1, segment);
                Assert.AreEqual(2L, batch);
                Assert.AreEqual(frames + 4 * (2 * sizeof(double) + sizeof(byte)), spool);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                double markerClock = origin.ClockTime;
                Assert.AreEqual(markerClock, replay.ClockTime);
                Assert.AreEqual(origin.GameTime, replay.GameTime);
                Assert.IsTrue(origin.PlayerLocomotive.Wiper);
                Assert.IsTrue(replay.PlayerLocomotive.Wiper);
                origin.Log.TakeOverReplay();
                replay.Log.TakeOverReplay();
                origin.Update(step);
                replay.Update(step);
                Assert.AreEqual(markerClock + step, replay.ClockTime);
                Assert.AreEqual(origin.GameTime, replay.GameTime);
                Assert.AreEqual(origin.PlayerLocomotive.Train.FrontLocation, replay.PlayerLocomotive.Train.FrontLocation);
                Assert.AreEqual(origin.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI, replay.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI, 0.001f);

                (Simulation earlierMarker, int? earlierSegment, _, _, _) = await CommandLog.ReplayJournalUsingInterimCheckpointAsync(
                    pairs, firstBatchMarker, session, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsNull(earlierSegment, "A batch-end snapshot cannot restore a marker inside that batch.");
                await CommandJournalRecovery.AdvanceToMarkerAsync(earlierMarker, token).ConfigureAwait(false);
                Assert.AreEqual(markerClock - routeShift - 3 * step, earlierMarker.ClockTime);

                await SetInterimFixtureReverserAsync(pair.JournalPath, 1, MidpointDirection.Forward, token).ConfigureAwait(false);
                Simulation rejected = null;
                (Simulation retry, int? retrySegment, long? retryBatch, _, _) = await CommandLog.ReplayJournalUsingInterimCheckpointAsync(pairs, destination, session, TrackFirstAttemptAsync, token).ConfigureAwait(false);
                Assert.IsNotNull(rejected);
                Assert.AreEqual(ReplayPlaybackState.Failed, rejected.Log.Status);
                Assert.AreEqual(1, retrySegment);
                Assert.AreEqual(1L, retryBatch);
                Assert.AreEqual(ReplayPlaybackState.Complete, retry.Log.Status);
                Assert.AreEqual(markerClock, retry.ClockTime);
                Assert.AreEqual(MidpointDirection.Forward, retry.PlayerLocomotive.Direction);
                Assert.IsTrue(retry.PlayerLocomotive.Wiper);

                await File.WriteAllBytesAsync(pair.JournalPath + ".interim1", [0x01], token).ConfigureAwait(false);
                (Simulation older, int? olderSegment, long? olderBatch, _, _) = await ReplayAsync().ConfigureAwait(false);
                Assert.AreEqual(1, olderSegment);
                Assert.AreEqual(1L, olderBatch);
                Assert.AreEqual(markerClock, older.ClockTime);

                await File.WriteAllBytesAsync(pair.JournalPath + ".interim0", [0x01], token).ConfigureAwait(false);
                (Simulation fallback, int? fallbackSegment, long? fallbackBatch, _, _) = await ReplayAsync().ConfigureAwait(false);
                Assert.IsNull(fallbackSegment);
                Assert.IsNull(fallbackBatch);
                await CommandJournalRecovery.AdvanceToMarkerAsync(fallback, token).ConfigureAwait(false);
                Assert.AreEqual(markerClock, fallback.ClockTime);
                Assert.IsTrue(fallback.PlayerLocomotive.Wiper);

                async Task<Simulation> InitializeAsync(ProfileSelectionsModel selections, CancellationToken cancellation)
                {
                    Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellation).ConfigureAwait(false);
                    fresh.SetExploreThroughActivity(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(selections.WagonSetId),
                        selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
                    fresh.GamePaused = false;
                    return fresh;
                }
                Task<(Simulation, int?, long?, long, long)> ReplayAsync() =>
                    CommandLog.ReplayJournalUsingInterimCheckpointAsync(pairs, destination, session, InitializeAsync, token);

                async Task<Simulation> TrackFirstAttemptAsync(ProfileSelectionsModel selections, CancellationToken cancellation)
                {
                    Simulation attempt = await InitializeAsync(selections, cancellation).ConfigureAwait(false);
                    rejected ??= attempt;
                    return attempt;
                }

                async Task WaitForSlotAsync(int slot)
                {
                    using (CancellationTokenSource wait = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        wait.CancelAfter(TimeSpan.FromSeconds(10));
                        while (!File.Exists(FormattableString.Invariant($"{pair.JournalPath}.interim{slot}")))
                            await Task.Delay(20, wait.Token).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task CancellingStagedJournalReplayPreventsPlaybackAndTakeoverAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CancellingStagedJournalReplayPreventsPlaybackAndTakeoverAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-replay-cancel-");
            try
            {
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
                Guid destination = Guid.NewGuid();
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    live.Update(RolloverRecoveryStep);
                    await CommitRolloverTestMarkerAsync(live, token).ConfigureAwait(false);
                    live.Log.SetWiperState(true);
                    live.Update(RolloverRecoveryStep);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(destination));
                }
                finally
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], destination,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                try
                {
                    Assert.AreEqual(ReplayPlaybackState.Running, replay.Log.Status);
                    double startClock = replay.ClockTime;
                    CancellationToken canceled = new CancellationToken(true);
                    OperationCanceledException error = await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(replay, canceled)).ConfigureAwait(false);
                    Assert.AreEqual(canceled, error.CancellationToken);
                    Assert.AreEqual(ReplayPlaybackState.Failed, replay.Log.Status);
                    Assert.IsFalse(replay.Log.JournalTakeoverReady);
                    Assert.AreEqual(startClock, replay.ClockTime);
                    Assert.IsFalse(replay.PlayerLocomotive.Wiper);
                }
                finally
                {
                    replay.Stop();
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        private static async Task SetInterimFixtureReverserAsync(string journalPath, int slot, MidpointDirection direction, CancellationToken token)
        {
            // Use the real codec to preserve the binding and change only a state checked during replay.
            const BindingFlags staticCodec = BindingFlags.Static | BindingFlags.NonPublic;
            const BindingFlags instanceCodec = BindingFlags.Instance | BindingFlags.NonPublic;
            Type checkpointType = typeof(CommandLog).Assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalInterimCheckpoint", true);
            string path = (string)checkpointType.GetMethod("SlotPath", staticCodec).Invoke(null, [journalPath, slot]);
            Task<(long Batch, ImmutableArray<byte> PrefixDigest)> readHeader = (Task<(long, ImmutableArray<byte>)>)checkpointType.GetMethod("ReadHeaderAsync", staticCodec).Invoke(null, [path, token]);
            (long batch, ImmutableArray<byte> prefixDigest) = await readHeader.ConfigureAwait(false);
            Task read = (Task)checkpointType.GetMethod("ReadBoundAsync", staticCodec).Invoke(null, [path, batch, prefixDigest, token]);
            await read.ConfigureAwait(false);
            object checkpoint = read.GetType().GetProperty("Result").GetValue(read);
            object baseline = checkpointType.GetMethod("ReadBaseline", instanceCodec).Invoke(checkpoint, null);
            Type baselineType = baseline.GetType();
            SimulatorSaveState snapshot = (SimulatorSaveState)baselineType.GetProperty("Snapshot").GetValue(baseline);
            SimulatorSaveState changedSnapshot = snapshot with { Trains = [snapshot.Trains.Single() with { MultiUnitDirection = direction }] };
            baselineType.GetField("<Snapshot>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(baseline, changedSnapshot);
            checkpointType.GetProperty("Snapshot").SetValue(checkpoint, ImmutableArray.CreateRange(MemoryPackSerializer.Serialize(baselineType, baseline)));
            await ((Task)checkpointType.GetMethod("PublishAsync", instanceCodec).Invoke(checkpoint, [journalPath, slot])).ConfigureAwait(false);
        }

        private static async Task CommitRolloverTestMarkerAsync(Simulation simulator, CancellationToken token)
        {
            Task<bool> durability = simulator.Log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid());
            while (!durability.IsCompleted)
            {
                token.ThrowIfCancellationRequested();
                simulator.Update(0);
                if (!durability.IsCompleted)
                    await Task.Delay(1, token).ConfigureAwait(false);
            }
            Assert.IsTrue(await durability.ConfigureAwait(false));
        }

        [TestMethod]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task ExploreJournalRollsOverDuringHeldEngineBrakeAndReplaysPinnedSaveAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalRollsOverDuringHeldEngineBrakeAndReplaysPinnedSaveAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-rollover-");
            Guid sessionId = Guid.NewGuid();
            Guid beforeSplit = Guid.NewGuid();
            Guid pinned = Guid.NewGuid();
            const string profileName = "Rollover Explore";
            string recoveryRoot = Path.Combine(directory.FullName, "Recovery");
            string sessionRoot = Path.Combine(recoveryRoot, sessionId.ToString("N"));
            (string JournalPath, string BaselinePath) root = RetainedPair(sessionRoot, "0001");
            string checkpointPath = Path.Combine(directory.FullName, "Pinned" + FileNameExtensions.SaveFile);
            string earlierPath = Path.Combine(directory.FullName, "BeforeSplit" + FileNameExtensions.SaveFile);

            try
            {
                Directory.CreateDirectory(sessionRoot);
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content"),
                    TractionSwitchDevice.None, false, false, 3, profileName).ConfigureAwait(false);
                live.ShortJournalRollover = true;
                ProfileSelectionsModel selections = StartupSelections(live);
                Viewer viewer = CreateDrivingViewer(live);
                double markerClock = live.ClockTime;
                float initialBrake = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                float heldBrake;
                string firstPart;
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                CommandJournalDrainResult drain;
                try
                {
                    TriggerKey(viewer, UserCommand.ControlEngineBrakeIncrease, KeyEventType.KeyPressed);
                    Assert.AreEqual(1f, live.PlayerLocomotive.EngineBrakeController.UpdateValue);
                    Assert.IsFalse(live.PlayerLocomotive.Wiper);

                    GameSaveState earlierCheckpoint = await SnapshotCheckpointAsync().ConfigureAwait(false);
                    await CommitMarkerAsync(beforeSplit).ConfigureAwait(false);
                    await PublishCheckpointAsync(earlierPath, beforeSplit, earlierCheckpoint).ConfigureAwait(false);
                    Assert.IsEmpty(Directory.GetFiles(sessionRoot, "*.part"));

                    live.Log.UpdateLiveExploreWeather(new ElapsedTime(0, 0), _ => live.Weather.FogVisibilityDistance = -5);
                    string[] parts = await CommitThroughSplitAsync(1).ConfigureAwait(false);
                    firstPart = Path.GetFileName(parts.Single());

                    live.Log.SetWiperState(true);
                    GameSaveState checkpoint = await SnapshotCheckpointAsync().ConfigureAwait(false);
                    await CommitMarkerAsync(pinned).ConfigureAwait(false);
                    await PublishCheckpointAsync(checkpointPath, pinned, checkpoint).ConfigureAwait(false);

                    live.Log.SetWiperState(false);
                    Assert.HasCount(2, await CommitThroughSplitAsync(2).ConfigureAwait(false));
                    Assert.AreEqual(markerClock, live.ClockTime, "All marker commits must share a clock.");
                    Assert.AreEqual(1f, live.PlayerLocomotive.EngineBrakeController.UpdateValue);

                    live.Update(RolloverRecoveryStep);
                    heldBrake = live.PlayerLocomotive.EngineBrakeController.CurrentValue;
                    Assert.IsGreaterThan(initialBrake, heldBrake);
                    TriggerKey(viewer, UserCommand.ControlEngineBrakeIncrease, KeyEventType.KeyReleased);
                    live.Update(RolloverRecoveryStep);
                }
                finally
                {
                    drain = await recording.StopAsync().ConfigureAwait(false);
                }
                Assert.IsTrue(drain.CompletedCleanly);

                ImmutableArray<(string JournalPath, string BaselinePath)> pairs = RecoveryCatalog.DiscoverSessionPairs(sessionRoot);
                Assert.AreEqual(root, pairs.Single(), "Physical rollover must not create another retained baseline/journal pair.");
                Assert.HasCount(1, Directory.GetFiles(sessionRoot, "*.baseline"));
                Simulation before = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, beforeSplit, InitializeAsync, token).ConfigureAwait(false);
                await AssertPinnedState(before, false).ConfigureAwait(false);
                Simulation local = await CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, recoveryRoot, profileName, InitializeAsync, token).ConfigureAwait(false);
                await AssertPinnedState(local, true).ConfigureAwait(false);
                Simulation previous = await CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(checkpointPath, directory.FullName, recoveryRoot, profileName, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsFalse(previous.PlayerLocomotive.Wiper, "Visible replay must start before the same-clock wiper input in the continuation.");
                Assert.IsNull(previous.Log.JournalWeatherLimitationClock, "The limitation comes after the earlier marker, even at the same clock.");
                await AssertPinnedState(previous, true).ConfigureAwait(false);

                (Simulation held, bool heldIncomplete) = await CommandLog.RecoverCommandJournalAsync(pairs, RolloverRecoveryStep, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsFalse(heldIncomplete);
                await CommandJournalRecovery.AdvanceToCutoffAsync(held, token).ConfigureAwait(false);
                Assert.AreEqual(markerClock + RolloverRecoveryStep, held.ClockTime);
                Assert.AreEqual(heldBrake, held.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(1f, held.PlayerLocomotive.EngineBrakeController.UpdateValue, "The exclusive cutoff must not apply the release.");
                Assert.IsFalse(held.PlayerLocomotive.Wiper, "Recovery must include the same-clock input after the pinned marker.");

                (Simulation released, bool releasedIncomplete) = await CommandLog.RecoverCommandJournalAsync(pairs, 0, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsFalse(releasedIncomplete);
                await CommandJournalRecovery.AdvanceToCutoffAsync(released, token).ConfigureAwait(false);
                Assert.AreEqual(markerClock + 2 * RolloverRecoveryStep, released.ClockTime);
                Assert.AreEqual(heldBrake, released.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, released.PlayerLocomotive.EngineBrakeController.UpdateValue);

                string packPath = Path.Combine(directory.FullName, "Pinned.savepack");
                string importedRoot = directory.CreateSubdirectory("Imported").FullName;
                await CommandLog.ExportCheckpointSavePackAsync(checkpointPath, packPath, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(packPath, importedRoot, token).ConfigureAwait(false);
                string importedSave = Path.Combine(importedRoot, Path.GetFileName(checkpointPath));
                string absentRecovery = Path.Combine(importedRoot, "Recovery");

                ZipArchive archive;
                await using ((archive = await ZipFile.OpenReadAsync(Path.ChangeExtension(importedSave, FileNameExtensions.JournalReplayFile), token).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Assert.HasCount(3, archive.Entries, "Portable replay must contain only the baseline, root journal and marker's continuation.");
                    Assert.IsNotNull(archive.GetEntry(firstPart));
                }
                Simulation portable = await CommandLog.ReplayBoundJournalMarkerAsync(importedSave, absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                await AssertPinnedState(portable, true).ConfigureAwait(false);
                Assert.IsFalse(Directory.Exists(absentRecovery));

                string repackedPath = Path.Combine(directory.FullName, "Repacked.savepack");
                string repackedRoot = directory.CreateSubdirectory("Repacked").FullName;
                await CommandLog.ExportCheckpointSavePackAsync(importedSave, repackedPath, absentRecovery, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(repackedPath, repackedRoot, token).ConfigureAwait(false);
                Simulation repacked = await CommandLog.ReplayBoundJournalMarkerAsync(Path.Combine(repackedRoot, Path.GetFileName(checkpointPath)),
                    absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                await AssertPinnedState(repacked, true).ConfigureAwait(false);

                string earlierPack = Path.Combine(directory.FullName, "BeforeSplit.savepack");
                await CommandLog.ExportCheckpointSavePackAsync(earlierPath, earlierPack, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(earlierPack, importedRoot, token).ConfigureAwait(false);
                string importedEarlierSave = Path.Combine(importedRoot, Path.GetFileName(earlierPath));
                await using ((archive = await ZipFile.OpenReadAsync(Path.ChangeExtension(importedEarlierSave, FileNameExtensions.JournalReplayFile), token).ConfigureAwait(false)).ConfigureAwait(false))
                {
                    Assert.HasCount(2, archive.Entries, "A marker at the end of the root must not export any continuations.");
                }
                Simulation portableEarlier = await CommandLog.ReplayBoundJournalMarkerAsync(importedEarlierSave, absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                await AssertPinnedState(portableEarlier, false).ConfigureAwait(false);

                Simulation staged = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, pinned, InitializeAsync, token).ConfigureAwait(false);
                Directory.Move(sessionRoot, Path.Combine(directory.FullName, "ArchivedSource"));
                await AssertPinnedState(staged, true).ConfigureAwait(false);

                async Task<GameSaveState> SnapshotCheckpointAsync() => new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation, GameTime = live.GameTime },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = selections,
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                        Viewer = new ViewerSaveState
                        {
                            PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                            PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                        },
                    },
                };

                async Task PublishCheckpointAsync(string path, Guid marker, GameSaveState checkpoint)
                {
                    byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(path, checkpoint, token).ConfigureAwait(false);
                    await GameSaveFile.PublishMarkerTimelineLinkAsync(path, sessionId, marker, digest, token).ConfigureAwait(false);
                }

                async Task<string[]> CommitThroughSplitAsync(int count)
                {
                    for (int batch = 0; batch < RolloverBatchesPerFile; batch++)
                    {
                        await CommitMarkerAsync(Guid.NewGuid()).ConfigureAwait(false);
                        string[] parts = Directory.GetFiles(sessionRoot, "*.part");
                        if (parts.Length >= count)
                            return parts;
                    }
                    throw new AssertFailedException("The recorder did not split within its maximum batch count.");
                }

                async Task CommitMarkerAsync(Guid marker)
                {
                    Task<bool> durability = live.Log.CaptureDurableJournalSaveMarkerAsync(marker);
                    while (!durability.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        live.Update(0);
                        if (!durability.IsCompleted)
                            await Task.Delay(1, token).ConfigureAwait(false);
                    }
                    Assert.IsTrue(await durability.ConfigureAwait(false), $"Marker {marker} was not durably committed.");
                }

                Task<Simulation> InitializeAsync(ProfileSelectionsModel origin, CancellationToken cancellationToken) => InitializeRetainedRecoveryAsync(live, origin, cancellationToken);

                async Task AssertPinnedState(Simulation replay, bool wiper)
                {
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Log.Status);
                    Assert.AreEqual(markerClock, replay.ClockTime);
                    Assert.AreEqual(initialBrake, replay.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                    Assert.AreEqual(1f, replay.PlayerLocomotive.EngineBrakeController.UpdateValue);
                    Assert.AreEqual(wiper, replay.PlayerLocomotive.Wiper, "Same-clock inputs must not cross the exact marker.");
                    Assert.AreEqual(wiper ? markerClock : (double?)null, replay.Log.JournalWeatherLimitationClock,
                        "Only the destination includes the weather limitation and the later wiper input.");
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task ExploreRetainedPlaybackValidatesHistoryBeyondFormerStepRecordingCapsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreRetainedPlaybackValidatesHistoryBeyondFormerStepRecordingCapsAsync), [], TestContext).ConfigureAwait(false))
                return;

            const int targetBatches = 4321; // Twelve hours at ten-second commit intervals, plus one commit.
            const int stepsPerDenseBatch = 4096;
            const int denseBatches = 633; // More than 2.59 million recorded updates, without running physics.
            const int inputsPerDenseBatch = 64;
            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-long-retention-");
            Guid sessionId = Guid.NewGuid();
            Guid zeroClockDestination = Guid.NewGuid();
            Guid destination = Guid.NewGuid();
            string recoveryRoot = Path.Combine(directory.FullName, "Recovery");
            string sessionRoot = Path.Combine(recoveryRoot, sessionId.ToString("N"));
            (string JournalPath, string BaselinePath) root = RetainedPair(sessionRoot, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(sessionRoot, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Directory.CreateDirectory(sessionRoot);
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                // Drive real recorder boundaries directly; zero-duration steps fill the retained history without running physics.
                const System.Reflection.BindingFlags instance = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                object periodic = typeof(CommandLog).GetField("periodicCommandJournal", instance).GetValue(live.Log);
                Type periodicType = periodic.GetType();
                Action<double> recordStep = periodicType.GetMethod("RecordStep", instance).CreateDelegate<Action<double>>(periodic);
                Action<double> commit = periodicType.GetMethod("CommitAtBoundary", instance).CreateDelegate<Action<double>>(periodic);
                System.Reflection.FieldInfo writeCycle = periodicType.GetField("writeCycle", instance);
                double originClock = live.ClockTime;
                for (int batch = 0; batch < targetBatches; batch++)
                {
                    token.ThrowIfCancellationRequested();
                    if (batch < denseBatches)
                    {
                        for (int step = 0; step < stepsPerDenseBatch; step++)
                            recordStep(0);
                        for (int input = 1; input < inputsPerDenseBatch; input++)
                            Assert.IsTrue(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                    }

                    Task<bool> marker = live.Log.CaptureDurableJournalSaveMarkerAsync(batch == 0 ? zeroClockDestination : Guid.NewGuid());
                    commit(originClock);
                    Task write = Assert.IsInstanceOfType<Task>(writeCycle.GetValue(periodic), $"Batch {batch + 1} was not submitted.");
                    await write.WaitAsync(token).ConfigureAwait(false);
                    commit(originClock); // Collect the completed write and acknowledge its marker.
                    Assert.IsTrue(marker.IsCompletedSuccessfully && await marker.ConfigureAwait(false), $"Batch {batch + 1} did not commit.");
                }

                Assert.IsEmpty(RecoveryCatalog.DiscoverCandidates(recoveryRoot), "An active root remains exclusively locked after rollover.");
                // The handoff baseline keeps accelerated playback short. Staging still validates every predecessor batch.
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                periodic = typeof(CommandLog).GetField("periodicCommandJournal", instance).GetValue(live.Log);
                commit = periodicType.GetMethod("CommitAtBoundary", instance).CreateDelegate<Action<double>>(periodic);
                for (int batch = 0; batch < 2 * RolloverBatchesPerFile; batch++)
                {
                    Task<bool> marker = live.Log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid());
                    commit(originClock);
                    Task write = Assert.IsInstanceOfType<Task>(writeCycle.GetValue(periodic));
                    await write.WaitAsync(token).ConfigureAwait(false);
                    commit(originClock);
                    Assert.IsTrue(marker.IsCompletedSuccessfully && await marker.ConfigureAwait(false));
                }
                Assert.IsFalse(live.PlayerLocomotive.Wiper);
                live.Log.SetWiperState(true);
                live.Update(RolloverRecoveryStep);
                double markerClock = live.ClockTime;
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(destination));
                live.Log.SetWiperState(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                ImmutableArray<(string JournalPath, string BaselinePath)> pairs = RecoveryCatalog.DiscoverSessionPairs(sessionRoot);
                Assert.AreSequenceEqual(new[] { root, successor }, pairs.ToArray());
                string continuation = Directory.GetFiles(sessionRoot, Path.GetFileName(root.JournalPath) + ".*.part").Order(StringComparer.Ordinal).Last();
                DateTime rootWriteTime = File.GetLastWriteTimeUtc(root.JournalPath);
                DateTime successorWriteTime = File.GetLastWriteTimeUtc(successor.JournalPath);
                DateTime lastJournalWriteTime = rootWriteTime > successorWriteTime ? rootWriteTime : successorWriteTime;
                File.SetLastWriteTimeUtc(continuation, lastJournalWriteTime.AddMinutes(1));
                using (FileStream unavailablePart = File.Open(continuation, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    RecoveryCandidate candidate = RecoveryCatalog.DiscoverCandidates(recoveryRoot).Single();
                    Assert.IsTrue(candidate.RecoverAvailable);
                    Assert.AreEqual(lastJournalWriteTime, candidate.LastWriteUtc, "Discovery does not follow the continuation chain beyond the bounded legacy lookup.");
                }

                Simulation zeroClockReplay = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, zeroClockDestination, sessionId, 1,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                // This marker follows 4,096 zero-duration updates, more than one playback update can drain.
                await CommandJournalRecovery.AdvanceToMarkerAsync(zeroClockReplay, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, zeroClockReplay.Log.Status);
                Assert.AreEqual(originClock, zeroClockReplay.ClockTime);

                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, destination, sessionId, 2,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                Assert.AreEqual(originClock, replay.ClockTime);
                Assert.IsFalse(replay.PlayerLocomotive.Wiper);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Log.Status);
                Assert.AreEqual(markerClock, replay.ClockTime);
                Assert.IsTrue(replay.PlayerLocomotive.Wiper, "Playback must reach the marker but exclude the following same-clock input.");

                (Simulation recovered, bool incomplete) = await CommandLog.RecoverCommandJournalAsync(pairs, 0,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                Assert.IsFalse(incomplete);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.AreEqual(markerClock, recovered.ClockTime);
                Assert.IsTrue(recovered.PlayerLocomotive.Wiper, "Recovery must exclude the input at its cutoff clock.");

                replay.Log.TakeOverReplay();
                replay.Update(RolloverRecoveryStep);
                double nextClock = replay.ClockTime;
                Assert.AreEqual(markerClock + RolloverRecoveryStep, nextClock);
                double nextGameTime = replay.GameTime;
                float nextSpeed = replay.PlayerLocomotive.Train.SpeedMpS;
                float nextBrakePressure = replay.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI;

                string[] suffixParts = Directory.GetFiles(sessionRoot, "0002.journal.*.part").Order(StringComparer.Ordinal).ToArray();
                Assert.HasCount(2, suffixParts);
                long suffixFileBytes = new FileInfo(successor.JournalPath).Length + suffixParts.Sum(part => new FileInfo(part).Length);
                long originFileBytes = new FileInfo(root.JournalPath).Length + Directory.GetFiles(sessionRoot, "0001.journal.*.part").Sum(part => new FileInfo(part).Length);
                Assert.IsGreaterThan(suffixFileBytes * 100, originFileBytes);
                using (FileStream lockedOriginBaseline = File.Open(root.BaselinePath, FileMode.Open, FileAccess.Read, FileShare.None))
                using (FileStream lockedOriginJournal = File.Open(root.JournalPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    (Simulation fast, long frameBytes, long spoolBytes) = await CommandLog.ReplayJournalFromTrustedHandoffAsync(
                        RecoveryCatalog.DiscoverSessionPrefixPairs(sessionRoot, 2), destination, sessionId,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    Assert.IsTrue(frameBytes > 0 && frameBytes < suffixFileBytes);
                Assert.AreEqual(frameBytes + (2 * RolloverBatchesPerFile + 1) * (2 * sizeof(double) + sizeof(byte)), spoolBytes);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(fast, token).ConfigureAwait(false);
                    Assert.AreEqual(markerClock, fast.ClockTime);
                    Assert.IsTrue(fast.PlayerLocomotive.Wiper);
                    fast.Log.TakeOverReplay();
                    fast.Update(RolloverRecoveryStep);
                    Assert.AreEqual(nextClock, fast.ClockTime);
                    Assert.AreEqual(nextGameTime, fast.GameTime);
                    Assert.AreEqual(nextSpeed, fast.PlayerLocomotive.Train.SpeedMpS, 0.00001f);
                    Assert.AreEqual(nextBrakePressure, fast.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                }

                ImmutableArray<(string JournalPath, string BaselinePath)> suffix = [successor];
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RejectBeforeRestoreAsync([(successor.JournalPath, root.BaselinePath)], destination)).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RejectBeforeRestoreAsync(suffix, zeroClockDestination)).ConfigureAwait(false);
                File.Move(suffixParts[0], suffixParts[0] + ".held");
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RejectBeforeRestoreAsync(suffix, destination)).ConfigureAwait(false);

                Task RejectBeforeRestoreAsync(ImmutableArray<(string JournalPath, string BaselinePath)> candidate, Guid marker) =>
                    CommandLog.ReplayJournalFromTrustedHandoffAsync(candidate, marker, sessionId,
                        (_, _) => throw new AssertFailedException("The invalid suffix must not initialize a simulator."), token);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task ExploreManyPhysicalRolloversRecoverAndReplayPastInterruptedContinuationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreManyPhysicalRolloversRecoverAndReplayPastInterruptedContinuationAsync), [], TestContext).ConfigureAwait(false))
                return;

            const int rolloverCount = 20; // Many physical continuations from a single continuous recording, well beyond a single rollover.
            const int tailBatches = 5; // A partial next segment, short of its own rollover, holding the final marker.
            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-long-rollover-");
            Guid sessionId = Guid.NewGuid();
            Guid earlyMarker = Guid.NewGuid();
            Guid destination = Guid.NewGuid();
            const string profileName = "Long Rollover Explore";
            string recoveryRoot = Path.Combine(directory.FullName, "Recovery");
            string sessionRoot = Path.Combine(recoveryRoot, sessionId.ToString("N"));
            (string JournalPath, string BaselinePath) root = RetainedPair(sessionRoot, "0001");
            try
            {
                Directory.CreateDirectory(sessionRoot);
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content"),
                    TractionSwitchDevice.None, false, false, 3, profileName).ConfigureAwait(false);
                double originClock = live.ClockTime;
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                CommandJournalDrainResult drain;
                double destinationClock;
                GameSaveState checkpoint;
                try
                {
                    await CommitMarkerAsync(earlyMarker).ConfigureAwait(false);
                    for (int rollover = 1; rollover <= rolloverCount; rollover++)
                        await CommitThroughNextSplitAsync(rollover).ConfigureAwait(false);
                    Assert.HasCount(rolloverCount, Directory.GetFiles(sessionRoot, "*.part"), "The driven batches must roll over exactly the expected number of times.");

                    for (int batch = 1; batch < tailBatches; batch++)
                        await CommitMarkerAsync(Guid.NewGuid()).ConfigureAwait(false);
                    live.Log.SetWiperState(true);
                    await CommitMarkerAsync(destination).ConfigureAwait(false);
                    destinationClock = live.ClockTime;
                    // Snapshot the pinned save at the destination marker's own clock, not the later trailing commit:
                    // CommandLog verifies that a bound save's embedded game time matches the marker it is linked to.
                    checkpoint = new GameSaveState
                    {
                        Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation, GameTime = live.GameTime },
                        Payload = new GameSavePayload
                        {
                            ProfileSelections = StartupSelections(live),
                            Simulator = await live.Snapshot().ConfigureAwait(false),
                            Viewer = new ViewerSaveState
                            {
                                PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                                PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                            },
                        },
                    };
                    // Advance past the destination marker's clock and commit one more batch: an exclusive cutoff
                    // (margin 0) cannot safely distinguish same-clock batches from in-flight writes at the moment
                    // of a crash, so without this separation recovery would (correctly, by the documented exclusive-
                    // cutoff convention used elsewhere in this file) revert every zero-duration batch, including
                    // the destination marker itself.
                    live.Update(RolloverRecoveryStep);
                    await CommitMarkerAsync(Guid.NewGuid()).ConfigureAwait(false);
                }
                finally
                {
                    drain = await recording.StopAsync().ConfigureAwait(false);
                }
                Assert.IsTrue(drain.CompletedCleanly);
                double markerClock = live.ClockTime;
                Assert.AreEqual(originClock, destinationClock, "Zero-duration commits keep every batch at the origin clock up to the destination marker.");
                Assert.AreEqual(originClock + RolloverRecoveryStep, markerClock, "The trailing commit separates the destination marker from the exclusive recovery cutoff.");

                ImmutableArray<(string JournalPath, string BaselinePath)> pairs = RecoveryCatalog.DiscoverSessionPairs(sessionRoot);
                Assert.AreEqual(root, pairs.Single(), "Physical rollover alone must not consume a retained pair slot.");
                string[] parts = Directory.GetFiles(sessionRoot, "*.part").Order(StringComparer.Ordinal).ToArray();
                Assert.HasCount(rolloverCount, parts);
                long chainBytes = new FileInfo(root.JournalPath).Length + new FileInfo(root.BaselinePath).Length + parts.Sum(part => new FileInfo(part).Length);

                Task<Simulation> InitializeAsync(ProfileSelectionsModel selections, CancellationToken cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken);

                Stopwatch replayWatch = Stopwatch.StartNew();
                long managedBeforeReplay = GC.GetTotalMemory(false);
                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, destination, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                replayWatch.Stop();
                long managedAfterReplay = GC.GetTotalMemory(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Log.Status);
                Assert.AreEqual(destinationClock, replay.ClockTime);
                Assert.IsTrue(replay.PlayerLocomotive.Wiper, "Replay from Start must reach the final marker across every physical continuation file.");

                Stopwatch recoverWatch = Stopwatch.StartNew();
                (Simulation recovered, bool incomplete) = await CommandLog.RecoverCommandJournalAsync(pairs, 0, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                recoverWatch.Stop();
                long managedAfterRecovery = GC.GetTotalMemory(false);
                Assert.IsFalse(incomplete);
                Assert.AreEqual(markerClock, recovered.ClockTime);
                Assert.IsTrue(recovered.PlayerLocomotive.Wiper);

                TestContext.WriteLine(
                    $"[metrics] rollovers={rolloverCount} journalChainBytes={chainBytes} " +
                    $"replayFromStartMs={replayWatch.Elapsed.TotalMilliseconds:F1} recoverMs={recoverWatch.Elapsed.TotalMilliseconds:F1} " +
                    $"managedHeapDeltaReplayBytes={managedAfterReplay - managedBeforeReplay} managedHeapDeltaRecoverBytes={managedAfterRecovery - managedAfterReplay} " +
                    $"processPeakWorkingSetBytes={Process.GetCurrentProcess().PeakWorkingSet64}");

                string checkpointPath = Path.Combine(directory.FullName, "Pinned" + FileNameExtensions.SaveFile);
                byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(checkpointPath, checkpoint, token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(checkpointPath, sessionId, destination, digest, token).ConfigureAwait(false);

                string packPath = Path.Combine(directory.FullName, "Pinned.savepack");
                Stopwatch exportWatch = Stopwatch.StartNew();
                await CommandLog.ExportCheckpointSavePackAsync(checkpointPath, packPath, recoveryRoot, token).ConfigureAwait(false);
                exportWatch.Stop();
                long exportSize = new FileInfo(packPath).Length;

                string importedRoot = directory.CreateSubdirectory("Imported").FullName;
                await SavePackFile.ImportAsync(packPath, importedRoot, token).ConfigureAwait(false);
                string importedSave = Path.Combine(importedRoot, Path.GetFileName(checkpointPath));
                string absentRecovery = Path.Combine(importedRoot, "Recovery");
                int portableEntries;
                ZipArchive archive = await ZipFile.OpenReadAsync(Path.ChangeExtension(importedSave, FileNameExtensions.JournalReplayFile), token).ConfigureAwait(false);
                await using (archive.ConfigureAwait(false))
                {
                    portableEntries = archive.Entries.Count;
                    Assert.AreEqual(2 + rolloverCount, portableEntries, "Portable export must include every physical continuation file up to the marker.");
                }
                Simulation portable = await CommandLog.ReplayBoundJournalMarkerAsync(importedSave, absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(portable, token).ConfigureAwait(false);
                Assert.AreEqual(destinationClock, portable.ClockTime);
                Assert.IsTrue(portable.PlayerLocomotive.Wiper, "Portable replay must also reach the final marker across every continuation file.");

                const long portableJournalEntryLimit = 16L * 1024 * 1024;
                const long portableJournalTotalLimit = 16 * portableJournalEntryLimit;
                const int portableEntryCountLimit = 1056;
                long largestEntryBytes = parts.Select(part => new FileInfo(part).Length).DefaultIfEmpty(0).Max();
                long portableJournalBytes = new FileInfo(root.JournalPath).Length + parts.Sum(part => new FileInfo(part).Length);
                TestContext.WriteLine($"[metrics] exportMs={exportWatch.Elapsed.TotalMilliseconds:F1} exportSizeBytes={exportSize}");
                TestContext.WriteLine(
                    $"[limits] entries={portableEntries}/{portableEntryCountLimit} journalBytes={portableJournalBytes}/{portableJournalTotalLimit} largestEntryBytes={largestEntryBytes}/{portableJournalEntryLimit}");

                // Interrupt mid-rollover: a clean stop, then a torn trailing byte appended to the most recently published
                // continuation file, modeling a process termination partway through writing the next batch after a physical rollover.
                string interruptedRecoveryRoot = Path.Combine(directory.FullName, "Interrupted");
                string interruptedSessionRoot = Path.Combine(interruptedRecoveryRoot, sessionId.ToString("N"));
                Directory.CreateDirectory(interruptedSessionRoot);
                foreach (string source in Directory.EnumerateFiles(sessionRoot))
                    File.Copy(source, Path.Combine(interruptedSessionRoot, Path.GetFileName(source)));
                string interruptedNewestPart = Path.Combine(interruptedSessionRoot, Path.GetFileName(parts[^1]));
                using (FileStream tornContinuation = File.Open(interruptedNewestPart, FileMode.Append))
                {
                    tornContinuation.WriteByte(1);
                }

                ImmutableArray<(string JournalPath, string BaselinePath)> interruptedPairs = RecoveryCatalog.DiscoverSessionPairs(interruptedSessionRoot);
                (Simulation recoveredAfterCrash, bool tornTail) = await CommandLog.RecoverCommandJournalAsync(interruptedPairs, 0, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recoveredAfterCrash, token).ConfigureAwait(false);
                Assert.IsTrue(tornTail, "A write interrupted mid-rollover must be reported as an incomplete tail.");
                Assert.AreEqual(markerClock, recoveredAfterCrash.ClockTime, "Recovery must still reach the last fully committed marker, not the torn partial write.");
                Assert.IsTrue(recoveredAfterCrash.PlayerLocomotive.Wiper);

                Simulation replayAfterCrash = await CommandLog.ReplayCommandJournalToMarkerAsync(interruptedPairs, destination, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replayAfterCrash, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, replayAfterCrash.Log.Status);
                Assert.AreEqual(destinationClock, replayAfterCrash.ClockTime, "Replay from Start must reach the destination marker even after a torn write that follows it.");
                Assert.IsTrue(replayAfterCrash.PlayerLocomotive.Wiper);

                string missingPart = Path.Combine(interruptedSessionRoot, Path.GetFileName(parts[parts.Length / 2]));
                File.Move(missingPart, missingPart + ".held");
                Simulation earlyReplay = await CommandLog.ReplayCommandJournalToMarkerAsync(interruptedPairs, earlyMarker, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(earlyReplay, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, earlyReplay.Log.Status);
                Assert.AreEqual(originClock, earlyReplay.ClockTime);
                Assert.IsFalse(earlyReplay.PlayerLocomotive.Wiper, "A gap after the requested marker must not invalidate its intact prefix.");

                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, interruptedRecoveryRoot, profileName, false, RejectRestoreAsync, token)).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.RecoverCommandJournalAsync(interruptedPairs, 0, RejectRestoreAsync, token)).ConfigureAwait(false);

                string rejectedPackPath = Path.Combine(directory.FullName, "Rejected.savepack");
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ExportCheckpointSavePackAsync(checkpointPath, rejectedPackPath, interruptedRecoveryRoot, token)).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(rejectedPackPath), "A gap must not publish a save pack that promises portable replay.");

                static Task<Simulation> RejectRestoreAsync(ProfileSelectionsModel selections, CancellationToken cancellationToken)
                    => throw new AssertFailedException("A required continuation gap must be rejected before the simulator is restored.");

                async Task CommitThroughNextSplitAsync(int expectedPartCount)
                {
                    // The root first rolls on batch 33; later parts roll after 32 additional batches.
                    for (int batch = 0; batch <= RolloverBatchesPerFile; batch++)
                    {
                        await CommitMarkerAsync(Guid.NewGuid()).ConfigureAwait(false);
                        if (Directory.GetFiles(sessionRoot, "*.part").Length >= expectedPartCount)
                            return;
                    }
                    throw new AssertFailedException($"The recorder did not reach its {expectedPartCount} expected physical continuation(s).");
                }

                async Task CommitMarkerAsync(Guid marker)
                {
                    Task<bool> durability = live.Log.CaptureDurableJournalSaveMarkerAsync(marker);
                    while (!durability.IsCompleted)
                    {
                        token.ThrowIfCancellationRequested();
                        live.Update(0);
                        if (!durability.IsCompleted)
                            await Task.Delay(1, token).ConfigureAwait(false);
                    }
                    Assert.IsTrue(await durability.ConfigureAwait(false), $"Marker {marker} was not durably committed.");
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task ExploreSequentialHandoffsRefuseBeyondRetainedPairCeilingAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreSequentialHandoffsRefuseBeyondRetainedPairCeilingAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-native-pair-ceiling-");
            Guid sessionId = Guid.NewGuid();
            Guid earlyMarker = Guid.NewGuid();
            Guid finalMarker = Guid.NewGuid();
            const string profileName = "Pair Ceiling Explore";
            string recoveryRoot = Path.Combine(directory.FullName, "Recovery");
            string sessionRoot = Path.Combine(recoveryRoot, sessionId.ToString("N"));
            string checkpointPath = Path.Combine(directory.FullName, "Pinned" + FileNameExtensions.SaveFile);
            CommandJournalRecording recording = null;
            try
            {
                Directory.CreateDirectory(sessionRoot);
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content"),
                    TractionSwitchDevice.None, false, false, 3, profileName).ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                double markerClock = live.ClockTime;

                (string JournalPath, string BaselinePath) first = RetainedPair(sessionRoot, "0001");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(first.JournalPath, first.BaselinePath,
                    sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(earlyMarker));

                // A bounded number of sequential Resume/Recover-style handoffs, not real-time hours, drives the recording
                // to exactly the sixteen-pair ceiling that RecoveryCatalog.MaxRetainedPairs enforces.
                for (int segment = 2; segment <= RecoveryCatalog.MaxRetainedPairs; segment++)
                {
                    (string JournalPath, string BaselinePath) next = RetainedPair(sessionRoot, segment.ToString("D4", System.Globalization.CultureInfo.InvariantCulture));
                    recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                }

                ImmutableArray<(string JournalPath, string BaselinePath)> pairsBeforeRefusal = RecoveryCatalog.DiscoverSessionPairs(sessionRoot);
                Assert.HasCount(RecoveryCatalog.MaxRetainedPairs, pairsBeforeRefusal, "Exactly the retained pair ceiling must have been created so far.");
                // The newest pair's journal file is still open for exclusive writing by the live recording; only the
                // earlier, closed pairs can be read back and compared byte-for-byte. The active pair is instead
                // tracked by file length, which Windows reports without needing a sharable read handle.
                byte[][] contentBeforeRefusal = await ReadClosedPairBytesAsync(pairsBeforeRefusal).ConfigureAwait(false);
                long activeJournalLengthBeforeRefusal = new FileInfo(pairsBeforeRefusal[^1].JournalPath).Length;

                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(finalMarker));

                (string JournalPath, string BaselinePath) refused = RetainedPair(sessionRoot, "0017");
                InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.Contains("retained command journal segment limit", error.Message);
                Assert.IsFalse(File.Exists(refused.JournalPath), "A refused handoff must not create any new files.");
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                Assert.IsTrue(recording.RecordingActive, "A refused handoff must leave the active recording untouched.");

                ImmutableArray<(string JournalPath, string BaselinePath)> pairsAfterRefusal = RecoveryCatalog.DiscoverSessionPairs(sessionRoot);
                Assert.AreSequenceEqual(pairsBeforeRefusal.ToArray(), pairsAfterRefusal.ToArray(), "A refused handoff must not change the retained history.");
                byte[][] contentAfterRefusal = await ReadClosedPairBytesAsync(pairsAfterRefusal).ConfigureAwait(false);
                for (int pair = 0; pair < contentBeforeRefusal.Length; pair++)
                    Assert.AreSequenceEqual(contentBeforeRefusal[pair], contentAfterRefusal[pair], $"Retained file {pair} must be byte-identical after the refusal.");
                Assert.AreEqual(activeJournalLengthBeforeRefusal, new FileInfo(pairsAfterRefusal[^1].JournalPath).Length,
                    "A refused handoff must not append to the active journal file.");

                GameSaveState checkpoint = new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation, GameTime = live.GameTime },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = selections,
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                        Viewer = new ViewerSaveState
                        {
                            PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                            PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                        },
                    },
                };
                byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(checkpointPath, checkpoint, token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(checkpointPath, sessionId, finalMarker, digest, token).ConfigureAwait(false);

                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                Task<Simulation> InitializeAsync(ProfileSelectionsModel origin, CancellationToken cancellationToken) => InitializeRetainedRecoveryAsync(live, origin, cancellationToken);

                Simulation replayedEarly = await CommandLog.ReplayCommandJournalToMarkerAsync(pairsAfterRefusal, earlyMarker, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replayedEarly, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, replayedEarly.Log.Status);
                Assert.AreEqual(markerClock, replayedEarly.ClockTime);

                Simulation replayedFinal = await CommandLog.ReplayCommandJournalToMarkerAsync(pairsAfterRefusal, finalMarker, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replayedFinal, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, replayedFinal.Log.Status);
                Assert.AreEqual(markerClock, replayedFinal.ClockTime);

                Simulation resumed = await CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, recoveryRoot, profileName, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(resumed, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, resumed.Log.Status);
                Assert.AreEqual(markerClock, resumed.ClockTime);

                string packPath = Path.Combine(directory.FullName, "Pinned.savepack");
                string importedRoot = directory.CreateSubdirectory("Imported").FullName;
                await CommandLog.ExportCheckpointSavePackAsync(checkpointPath, packPath, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(packPath, importedRoot, token).ConfigureAwait(false);
                string importedSave = Path.Combine(importedRoot, Path.GetFileName(checkpointPath));
                string absentRecovery = Path.Combine(importedRoot, "Recovery");
                Simulation portable = await CommandLog.ReplayBoundJournalMarkerAsync(importedSave, absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(portable, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Complete, portable.Log.Status);
                Assert.AreEqual(markerClock, portable.ClockTime);

                TestContext.WriteLine(
                    $"[ceiling] retainedPairs={pairsAfterRefusal.Length} maxRetainedPairs={RecoveryCatalog.MaxRetainedPairs} refusalMessage=\"{error.Message}\"");

                async Task<byte[][]> ReadClosedPairBytesAsync(ImmutableArray<(string JournalPath, string BaselinePath)> pairsToRead)
                {
                    // Every baseline is written once and closed at handoff time. Only the newest pair's journal file
                    // remains open for exclusive writing by the live recording, so its journal is excluded here.
                    List<byte[]> content = new List<byte[]>(pairsToRead.Length * 2);
                    for (int index = 0; index < pairsToRead.Length; index++)
                    {
                        if (index < pairsToRead.Length - 1)
                            content.Add(await File.ReadAllBytesAsync(pairsToRead[index].JournalPath, token).ConfigureAwait(false));
                        content.Add(await File.ReadAllBytesAsync(pairsToRead[index].BaselinePath, token).ConfigureAwait(false));
                    }
                    return content.ToArray();
                }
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
