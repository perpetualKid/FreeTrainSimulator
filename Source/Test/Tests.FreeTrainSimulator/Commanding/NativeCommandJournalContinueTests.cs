using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(0d)]
        [DataRow(43200d)]
        public async Task ExactContinueRestoresTerminalStateAndRejectsMissingOrChangedEvidenceAsync(double shift)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExactContinueRestoresTerminalStateAndRejectsMissingOrChangedEvidenceAsync), [shift], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-continue-");
            Guid sessionId = Guid.NewGuid();
            Guid baselineId = Guid.NewGuid();
            DirectoryInfo recovery = directory.CreateSubdirectory("Recovery");
            string folder = recovery.CreateSubdirectory(sessionId.ToString("N")).FullName;
            string journal = Path.Combine(folder, "0001.journal");
            string baseline = Path.ChangeExtension(journal, ".baseline");
            string close = Path.Combine(folder, RecoveryCatalog.CleanCloseName);
            string snapshot = Path.Combine(folder, RecoveryCatalog.ContinueSnapshotName);
            CommandJournalRecording recording = null;
            try
            {
                const string profile = "Continue Explore";
                Simulation live = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "Content"),
                    TractionSwitchDevice.None, false, false, 3, profile).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journal, baseline, sessionId, baselineId, StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                live.Update(0);
                live.PlayerLocomotive.SetTrainBrakeValue(0.6f);
                live.GameSpeed = 1.5f;
                live.Log.ShiftRouteClock(shift, () => { });

                await live.Log.PublishCleanJournalCloseAsync(recording, folder, () => ValueTask.FromResult(new ViewerSaveState { SelectedCameraIndex = 2 })).ConfigureAwait(false);
                Assert.IsFalse(recording.RecordingActive);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.PublishCleanJournalCloseAsync(recording, folder, () => ValueTask.FromResult(new ViewerSaveState()))).ConfigureAwait(false);
                RecoveryCandidate candidate = RecoveryCatalog.DiscoverCandidates(recovery.FullName)[0];
                Assert.IsTrue(RecoveryCatalog.ContinueAvailable(candidate));
                using (RecoverySessionTrash.AcquireSessionLease(recovery.FullName, sessionId))
                {
                    Assert.IsEmpty(RecoveryCatalog.DiscoverTimelineCandidates(recovery.FullName));
                }
                RecoverySessionTrash.MoveToTrash(recovery.FullName, sessionId.ToString("N"));
                Assert.IsEmpty(RecoveryCatalog.DiscoverTimelineCandidates(recovery.FullName));
                Assert.HasCount(1, RecoverySessionTrash.DiscoverDeletedSessions(recovery.FullName));
                RecoverySessionTrash.RestoreFromTrash(recovery.FullName, sessionId.ToString("N"));
                Assert.IsEmpty(RecoverySessionTrash.DiscoverDeletedSessions(recovery.FullName));
                Assert.IsTrue(RecoveryCatalog.ContinueAvailable(RecoveryCatalog.DiscoverCandidates(recovery.FullName)[0]));

                byte[] originalJournal = await File.ReadAllBytesAsync(journal, token).ConfigureAwait(false);
                (Simulation continued, ViewerSaveState viewer) = await ContinueAsync().ConfigureAwait(false);
                Assert.IsTrue(continued.GamePaused);
                Assert.IsFalse(continued.Log.ReplayActive);
                Assert.AreEqual(2, viewer.SelectedCameraIndex);
                Assert.AreEqual(live.ClockTime, continued.ClockTime);
                Assert.AreEqual(live.GameTime, continued.GameTime);
                Assert.AreEqual(live.GameSpeed, continued.GameSpeed);
                Assert.AreEqual(0.6f, continued.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                continued.GamePaused = false;
                live.Update(0.125);
                continued.Update(0.125);
                Assert.AreEqual(live.ClockTime, continued.ClockTime);
                Assert.AreEqual(live.PlayerLocomotive.SpeedMpS, continued.PlayerLocomotive.SpeedMpS, 0.001f);
                Assert.AreEqual(live.PlayerLocomotive.TrainBrakeController.CurrentValue, continued.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.AreSequenceEqual(originalJournal, await File.ReadAllBytesAsync(journal, token).ConfigureAwait(false));

                byte[] closeRecord = await File.ReadAllBytesAsync(close, token).ConfigureAwait(false);
                File.Delete(close);
                Assert.IsFalse(RecoveryCatalog.ContinueAvailable(candidate));
                await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => ContinueAsync()).ConfigureAwait(false);
                await File.WriteAllBytesAsync(close, closeRecord, token).ConfigureAwait(false);
                byte[] snapshotBytes = await File.ReadAllBytesAsync(snapshot, token).ConfigureAwait(false);
                snapshotBytes[^1] ^= 1;
                await File.WriteAllBytesAsync(snapshot, snapshotBytes, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ContinueAsync()).ConfigureAwait(false);
                snapshotBytes[^1] ^= 1;
                await File.WriteAllBytesAsync(snapshot, snapshotBytes, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ContinueCommandJournalAsync(folder, "Wrong Profile", InitializeAsync, token)).ConfigureAwait(false);
                using (FileStream held = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await Assert.ThrowsExactlyAsync<IOException>(() => ContinueAsync()).ConfigureAwait(false);
                }

                Simulation changed = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "AlternateContent"), TractionSwitchDevice.None, false, false, 3, profile).ConfigureAwait(false);
                string changedJournal = Path.Combine(directory.FullName, "alternative.journal");
                CommandJournalRecording changedRecording = await changed.Log.StartRecoverableCommandJournalRecordingAsync(changedJournal, Path.ChangeExtension(changedJournal, ".baseline"), sessionId, baselineId, StartupSelections(changed), token).ConfigureAwait(false);
                changed.Update(0.125);
                changed.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                changed.Update(0);
                changed.PlayerLocomotive.SetTrainBrakeValue(0.8f);
                changed.Log.ShiftRouteClock(shift, () => { });
                Assert.IsTrue((await changedRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                byte[] changedBytes = await File.ReadAllBytesAsync(changedJournal, token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(journal, changedBytes, token).ConfigureAwait(false);
                InvalidDataException mismatch = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ContinueAsync()).ConfigureAwait(false);
                Assert.Contains("history does not match", mismatch.Message);

                await File.WriteAllBytesAsync(journal, [.. originalJournal, 1], token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ContinueAsync()).ConfigureAwait(false);

                Task<(Simulation, ViewerSaveState)> ContinueAsync() => CommandLog.ContinueCommandJournalAsync(folder, profile, InitializeAsync, token);
                Task<Simulation> InitializeAsync(ProfileSelectionsModel selections, CancellationToken cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }
    }
}