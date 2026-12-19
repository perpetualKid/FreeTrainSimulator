using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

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
        [DataRow(false, false, false)]
        [DataRow(true, false, false)]
        [DataRow(true, true, false)]
        [DataRow(true, false, true)]
        public async Task StartupCommandJournalRestoresFreshExploreAndPlaysDurablePrefixAsync(bool recordInput, bool tornTail, bool overflowManualHistory)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(StartupCommandJournalRestoresFreshExploreAndPlaysDurablePrefixAsync), [recordInput, tornTail, overflowManualHistory], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string journalPath = $"startup-brake-{Guid.NewGuid():N}.journal";
            string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                live.Update(0.125);
                live.PlayerLocomotive.SetTrainBrakeValue(0.25f);
                double baselineClock = live.ClockTime;
                TrainBrakeCaptureState baselineBrake = await CaptureBrakeAsync(live.PlayerLocomotive).ConfigureAwait(false);
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, Guid.NewGuid(), Guid.NewGuid(), selections, token).ConfigureAwait(false);
                try
                {
                    Assert.IsTrue(File.Exists(baselinePath));
                    selections.PathId = "mutated after startup";
                    if (overflowManualHistory)
                    {
                        IReplayEntry filler = new ReplaySaveMarker(baselineClock, "filler");
                        while (live.Log.ReplayHistory.Count < 1_000_000)
                            live.Log.ReplayHistory.Add(filler);
                    }
                    if (recordInput)
                    {
                        live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                        live.Update(0.25);
                    }
                    if (overflowManualHistory)
                    {
                        Assert.IsEmpty(live.Log.ReplayHistory);
                        Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(Path.ChangeExtension(journalPath, FileNameExtensions.ReplayFile), live.ClockTime));
                    }
                }
                finally
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }

                if (tornTail)
                {
                    FileStream tail = File.Open(journalPath, FileMode.Append, FileAccess.Write, FileShare.None);
                    await using (tail.ConfigureAwait(false))
                    {
                        await tail.WriteAsync(new byte[] { 1, 2, 3 }, token).ConfigureAwait(false);
                    }
                }
                byte[] originalJournal = await File.ReadAllBytesAsync(journalPath, token).ConfigureAwait(false);
                byte[] originalBaseline = await File.ReadAllBytesAsync(baselinePath, token).ConfigureAwait(false);
                MSTSLocomotive liveLocomotive = live.PlayerLocomotive;
                TrainBrakeCaptureState finalBrake = await CaptureBrakeAsync(liveLocomotive).ConfigureAwait(false);
                (Simulation replay, bool incompleteTail) = await StartupRecoveryOperation()(journalPath, baselinePath, InitializeAsync, token).ConfigureAwait(false);

                Assert.AreEqual(tornTail, incompleteTail);
                Assert.AreNotSame(live, replay);
                Assert.AreNotSame(liveLocomotive, replay.PlayerLocomotive);
                Assert.AreEqual(live.PathName, replay.PathName);
                Assert.AreEqual(live.InitialLocation, replay.InitialLocation);
                Assert.AreEqual(baselineClock, replay.ClockTime);
                TrainBrakeCaptureState restoredBrake = await CaptureBrakeAsync(replay.PlayerLocomotive).ConfigureAwait(false);
                AssertBrakeMotion(baselineBrake.Current.Motion, restoredBrake.Current.Motion);
                Assert.IsNull(restoredBrake.Started, "The startup snapshot is not an active brake checkpoint.");
                Func<bool> beginNext = JournalOperation<Func<bool>>(replay.Log, "BeginNextBrakeJournalBatch");
                if (recordInput)
                {
                    Assert.IsTrue(beginNext());
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(1).Status);
                    Assert.AreEqual(live.ClockTime, replay.ClockTime);
                    AssertBrakeMotion(finalBrake.Current.Motion, (await CaptureBrakeAsync(replay.PlayerLocomotive).ConfigureAwait(false)).Current.Motion);
                }
                Assert.IsFalse(beginNext());
                replay.Log.TakeOverReplay();
                Assert.IsFalse(replay.Log.ReplayOwnsInput);
                Assert.IsEmpty(replay.Log.ReplayHistory);
                Assert.AreSequenceEqual(originalJournal, await File.ReadAllBytesAsync(journalPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(originalBaseline, await File.ReadAllBytesAsync(baselinePath, token).ConfigureAwait(false));

                async Task<Simulation> InitializeAsync(ProfileSelectionsModel persisted, CancellationToken cancellationToken)
                {
                    Assert.AreEqual(ActivityType.Explorer, persisted.ActivityType);
                    Assert.AreEqual(live.RouteModel.Parent.Name, persisted.FolderName);
                    Assert.AreEqual(live.RouteModel.Id, persisted.RouteId);
                    Assert.AreEqual(live.PlayerPath.Id, persisted.PathId);
                    Assert.AreEqual(selections.WagonSetId, persisted.WagonSetId);
                    Assert.AreEqual(selections.StartTime, persisted.StartTime);
                    Assert.IsNull(persisted.GameSaveFile);
                    Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
                    fresh.SetExplore(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(persisted.WagonSetId), persisted.StartTime.ToTimeSpan(), persisted.Season, persisted.Weather);
                    fresh.GamePaused = false;
                    return fresh;
                }
            }
            finally
            {
                File.Delete(journalPath);
                File.Delete(baselinePath);
            }
        }

        [TestMethod]
        public async Task ExploreActivityCommandJournalReplaysMarkerAndStartsRecoveryBranchAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreActivityCommandJournalReplaysMarkerAndStartsRecoveryBranchAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-explore-activity-journal-");
            CommandJournalRecording branch = null;
            try
            {
                Simulation live = await CreateExploreActivityAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live) with { ActivityType = ActivityType.ExploreActivity };
                string journalPath = Path.Combine(directory.FullName, "0001.journal");
                string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
                Guid sessionId = Guid.NewGuid();
                Guid marker = Guid.NewGuid();
                live.UserSettings.ActivityRandomizationLevel = 1;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, sessionId, Guid.NewGuid(), selections, token)).ConfigureAwait(false);
                live.UserSettings.ActivityRandomizationLevel = 0;
                live.UserSettings.WeatherRandomizationLevel = 1;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, sessionId, Guid.NewGuid(), selections, token)).ConfigureAwait(false);
                live.UserSettings.WeatherRandomizationLevel = 0;
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                try
                {
                    Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => live.Log.BeginReplay(false, -1));
                    Assert.IsFalse(live.Log.ReplayOwnsInput);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                    live.Update(0.25);
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }

                using (FileStream baselineStream = File.OpenRead(baselinePath))
                {
                    RecoverySummary summary = await RecoveryBaselineHeaderCodec.ReadSummaryAsync(baselineStream, baselineStream.Length, sessionId, token).ConfigureAwait(false);
                    Assert.AreEqual(ActivityType.ExploreActivity, summary.Mode);
                    Assert.AreEqual(live.PlayerPath.Name, summary.PathName);
                }

                live.UserSettings.ActivityRandomizationLevel = 1;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker, InitializeExploreActivityAsync, token)).ConfigureAwait(false);
                live.UserSettings.ActivityRandomizationLevel = 0;
                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker,
                    InitializeExploreActivityAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                Assert.AreEqual(ActivityType.ExploreActivity, replay.ActivityType);
                Assert.IsNotNull(replay.ActivityRun);
                Assert.AreEqual(live.ClockTime, replay.ClockTime);
                Assert.AreEqual(live.PlayerLocomotive.TrainBrakeController.CurrentValue, replay.PlayerLocomotive.TrainBrakeController.CurrentValue);

                string branchJournalPath = Path.Combine(directory.FullName, "branch.journal");
                branch = await replay.Log.BranchRecoveredCommandJournalAsync(branchJournalPath, Path.ChangeExtension(branchJournalPath, ".baseline"),
                    Guid.NewGuid(), false, token).ConfigureAwait(false);
                Assert.IsTrue(branch.RecordingActive);
                Assert.IsTrue((await branch.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                async Task<Simulation> InitializeExploreActivityAsync(ProfileSelectionsModel persisted, CancellationToken cancellationToken)
                {
                    Assert.AreEqual(ActivityType.ExploreActivity, persisted.ActivityType);
                    Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
                    fresh.SetExploreThroughActivity(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(persisted.WagonSetId),
                        persisted.StartTime.ToTimeSpan(), persisted.Season, persisted.Weather);
                    fresh.GamePaused = false;
                    return fresh;
                }
            }
            finally
            {
                if (branch != null)
                    await branch.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task StartupCommandJournalRejectsUnpairedOrTornArtifactsBeforeInitializationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(StartupCommandJournalRejectsUnpairedOrTornArtifactsBeforeInitializationAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string journalPath = $"startup-brake-{Guid.NewGuid():N}.journal";
            string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
            string otherPath = Path.ChangeExtension(journalPath, ".other");
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                Guid baselineId = Guid.NewGuid();
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, Guid.NewGuid(), baselineId, StartupSelections(live), token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                CommandJournalRecording other = await live.Log.StartCommandJournalRecordingAsync(otherPath, Guid.NewGuid(), baselineId, token).ConfigureAwait(false);
                Assert.IsTrue((await other.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RecoverAsync(otherPath)).ConfigureAwait(false);
                byte[] journal = await File.ReadAllBytesAsync(journalPath, token).ConfigureAwait(false);
                File.Delete(journalPath);
                await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => RecoverAsync(journalPath)).ConfigureAwait(false);
                await File.WriteAllBytesAsync(journalPath, journal.AsMemory(0, journal.Length - 1), token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RecoverAsync(journalPath)).ConfigureAwait(false);

                await File.WriteAllBytesAsync(journalPath, journal, token).ConfigureAwait(false);
                byte[] baseline = await File.ReadAllBytesAsync(baselinePath, token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(baselinePath, baseline.AsMemory(0, baseline.Length - 1), token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => RecoverAsync(journalPath)).ConfigureAwait(false);

                Task RecoverAsync(string path) => StartupRecoveryOperation()(path, baselinePath, (_, _) => throw new AssertFailedException("Recovery initialized native content before validating the pair."), token);
            }
            finally
            {
                File.Delete(journalPath);
                File.Delete(baselinePath);
                File.Delete(otherPath);
            }
        }

        [TestMethod]
        public async Task StartupCommandJournalCancelsAndDoesNotReplaceExistingArtifactsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(StartupCommandJournalCancelsAndDoesNotReplaceExistingArtifactsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string journalPath = $"startup-brake-{Guid.NewGuid():N}.journal";
            string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
            const string existing = "pre-existing artifact";
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => StartAsync(new CancellationToken(true))).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(journalPath));
                Assert.IsFalse(File.Exists(baselinePath));

                await File.WriteAllTextAsync(baselinePath, existing, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<IOException>(() => StartAsync(token)).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(journalPath));
                Assert.AreEqual(existing, await File.ReadAllTextAsync(baselinePath, token).ConfigureAwait(false));
                Assert.IsEmpty(Directory.GetFiles(Environment.CurrentDirectory, Path.GetFileName(baselinePath) + ".*.tmp"));

                File.Delete(baselinePath);
                await File.WriteAllTextAsync(journalPath, existing, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<IOException>(() => StartAsync(token)).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(baselinePath));
                Assert.AreEqual(existing, await File.ReadAllTextAsync(journalPath, token).ConfigureAwait(false));

                File.Delete(journalPath);
                CommandJournalRecording recording = await StartAsync(token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Task<CommandJournalRecording> StartAsync(CancellationToken cancellationToken) => live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, Guid.NewGuid(), Guid.NewGuid(), selections, cancellationToken);
            }
            finally
            {
                File.Delete(journalPath);
                File.Delete(baselinePath);
            }
        }

        private static ProfileSelectionsModel StartupSelections(Simulation simulator) => new ProfileSelectionsModel
        {
            ActivityType = ActivityType.Explorer,
            FolderName = simulator.RouteModel.Parent.Name,
            RouteId = simulator.RouteModel.Id,
            PathId = simulator.PlayerPath.Id,
            WagonSetId = "Bridge",
            LocomotiveId = "BridgeEngine",
            GameSaveFile = "unrelated" + FileNameExtensions.SaveFile,
        };

        private static Func<string, string, Func<ProfileSelectionsModel, CancellationToken, Task<Simulation>>, CancellationToken, Task<(Simulation, bool)>> StartupRecoveryOperation() =>
            typeof(CommandLog).GetMethod("ResumeStartupBrakeJournalAsync", BindingFlags.Static | BindingFlags.NonPublic)
                .CreateDelegate<Func<string, string, Func<ProfileSelectionsModel, CancellationToken, Task<Simulation>>, CancellationToken, Task<(Simulation, bool)>>>();
    }
}