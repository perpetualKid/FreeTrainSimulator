using System;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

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

                    for (int batch = 1; batch < RolloverBatchesPerFile; batch++)
                        await CommitMarkerAsync(Guid.NewGuid()).ConfigureAwait(false);
                    GameSaveState earlierCheckpoint = await SnapshotCheckpointAsync().ConfigureAwait(false);
                    await CommitMarkerAsync(beforeSplit).ConfigureAwait(false);
                    await PublishCheckpointAsync(earlierPath, beforeSplit, earlierCheckpoint).ConfigureAwait(false);
                    Assert.IsEmpty(Directory.GetFiles(sessionRoot, "*.part"), "The root must still contain the first 32 commits.");

                    live.Log.SetWiperState(true);
                    GameSaveState checkpoint = await SnapshotCheckpointAsync().ConfigureAwait(false);
                    await CommitMarkerAsync(pinned).ConfigureAwait(false);
                    firstPart = Path.GetFileName(Directory.GetFiles(sessionRoot, "*.part").Single());
                    await PublishCheckpointAsync(checkpointPath, pinned, checkpoint).ConfigureAwait(false);

                    live.Log.SetWiperState(false);
                    for (int batch = 0; batch < RolloverBatchesPerFile; batch++)
                        await CommitMarkerAsync(Guid.NewGuid()).ConfigureAwait(false);
                    Assert.HasCount(2, Directory.GetFiles(sessionRoot, "*.part"));
                    Assert.AreEqual(markerClock, live.ClockTime, "All 65 marker commits must share a clock.");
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
                AssertPinnedState(before, false);
                Simulation local = await CommandLog.ReplayBoundJournalMarkerAsync(checkpointPath, recoveryRoot, profileName, InitializeAsync, token).ConfigureAwait(false);
                AssertPinnedState(local, true);
                Simulation previous = await CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(checkpointPath, recoveryRoot, profileName, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsFalse(previous.PlayerLocomotive.Wiper, "Visible replay must start before the same-clock wiper input in the continuation.");
                AssertPinnedState(previous, true);

                (Simulation held, bool heldIncomplete) = await CommandLog.RecoverCommandJournalAsync(pairs, RolloverRecoveryStep, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsFalse(heldIncomplete);
                CommandJournalRecovery.AdvanceToCutoff(held, token);
                Assert.AreEqual(markerClock + RolloverRecoveryStep, held.ClockTime);
                Assert.AreEqual(heldBrake, held.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(1f, held.PlayerLocomotive.EngineBrakeController.UpdateValue, "The exclusive cutoff must not apply the release.");
                Assert.IsFalse(held.PlayerLocomotive.Wiper, "Recovery must include the same-clock input after the pinned marker.");

                (Simulation released, bool releasedIncomplete) = await CommandLog.RecoverCommandJournalAsync(pairs, 0, InitializeAsync, token).ConfigureAwait(false);
                Assert.IsFalse(releasedIncomplete);
                CommandJournalRecovery.AdvanceToCutoff(released, token);
                Assert.AreEqual(markerClock + 2 * RolloverRecoveryStep, released.ClockTime);
                Assert.AreEqual(heldBrake, released.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                Assert.AreEqual(0f, released.PlayerLocomotive.EngineBrakeController.UpdateValue);

                string packPath = Path.Combine(directory.FullName, "Pinned.savepack");
                string importedRoot = directory.CreateSubdirectory("Imported").FullName;
                await CommandLog.ExportCheckpointSavePackAsync(checkpointPath, packPath, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(packPath, importedRoot, token).ConfigureAwait(false);
                string importedSave = Path.Combine(importedRoot, Path.GetFileName(checkpointPath));
                string absentRecovery = Path.Combine(importedRoot, "Recovery");
                await using (ZipArchive archive = await ZipFile.OpenReadAsync(
                    Path.ChangeExtension(importedSave, FileNameExtensions.JournalReplayFile), token).ConfigureAwait(false))
                {
                    Assert.HasCount(3, archive.Entries, "Portable replay must contain only the baseline, root journal and marker's continuation.");
                    Assert.IsNotNull(archive.GetEntry(firstPart));
                }
                Simulation portable = await CommandLog.ReplayBoundJournalMarkerAsync(importedSave, absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                AssertPinnedState(portable, true);
                Assert.IsFalse(Directory.Exists(absentRecovery));

                string repackedPath = Path.Combine(directory.FullName, "Repacked.savepack");
                string repackedRoot = directory.CreateSubdirectory("Repacked").FullName;
                await CommandLog.ExportCheckpointSavePackAsync(importedSave, repackedPath, absentRecovery, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(repackedPath, repackedRoot, token).ConfigureAwait(false);
                Simulation repacked = await CommandLog.ReplayBoundJournalMarkerAsync(Path.Combine(repackedRoot, Path.GetFileName(checkpointPath)),
                    absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                AssertPinnedState(repacked, true);

                string earlierPack = Path.Combine(directory.FullName, "BeforeSplit.savepack");
                await CommandLog.ExportCheckpointSavePackAsync(earlierPath, earlierPack, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(earlierPack, importedRoot, token).ConfigureAwait(false);
                string importedEarlierSave = Path.Combine(importedRoot, Path.GetFileName(earlierPath));
                await using (ZipArchive archive = await ZipFile.OpenReadAsync(
                    Path.ChangeExtension(importedEarlierSave, FileNameExtensions.JournalReplayFile), token).ConfigureAwait(false))
                {
                    Assert.HasCount(2, archive.Entries, "A marker at the end of the root must not export any continuations.");
                }
                Simulation portableEarlier = await CommandLog.ReplayBoundJournalMarkerAsync(importedEarlierSave, absentRecovery, profileName, true, InitializeAsync, token).ConfigureAwait(false);
                AssertPinnedState(portableEarlier, false);

                Simulation staged = await CommandLog.ReplayCommandJournalToMarkerAsync(pairs, pinned, InitializeAsync, token).ConfigureAwait(false);
                Directory.Move(sessionRoot, Path.Combine(directory.FullName, "ArchivedSource"));
                AssertPinnedState(staged, true);

                async Task<GameSaveState> SnapshotCheckpointAsync() => new GameSaveState
                {
                    Path = live.PathName,
                    InitialLocation = live.InitialLocation,
                    GameTime = live.GameTime,
                    ProfileSelections = selections,
                    SimulatorSaveState = await live.Snapshot().ConfigureAwait(false),
                    ViewerSaveState = new ViewerSaveState
                    {
                        PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                        PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                    },
                };

                async Task PublishCheckpointAsync(string path, Guid marker, GameSaveState checkpoint)
                {
                    byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(path, checkpoint, token).ConfigureAwait(false);
                    await GameSaveFile.PublishMarkerTimelineLinkAsync(path, sessionId, marker, digest, token).ConfigureAwait(false);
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

                Task<Simulation> InitializeAsync(ProfileSelectionsModel origin, CancellationToken cancellationToken) =>
                    InitializeRetainedRecoveryAsync(live, origin, cancellationToken);

                void AssertPinnedState(Simulation replay, bool wiper)
                {
                    CommandJournalRecovery.AdvanceToMarker(replay, token);
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Log.Status);
                    Assert.AreEqual(markerClock, replay.ClockTime);
                    Assert.AreEqual(initialBrake, replay.PlayerLocomotive.EngineBrakeController.CurrentValue, 0.001f);
                    Assert.AreEqual(1f, replay.PlayerLocomotive.EngineBrakeController.UpdateValue);
                    Assert.AreEqual(wiper, replay.PlayerLocomotive.Wiper, "Same-clock inputs must not cross the exact marker.");
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }
    }
}
