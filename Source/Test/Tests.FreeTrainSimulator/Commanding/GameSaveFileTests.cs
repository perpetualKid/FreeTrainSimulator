using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class GameSaveFileTests
    {
        public TestContext TestContext { get; set; }

        private static readonly bool[] expected = new[] { false, true, false };

        [TestMethod]
        public async Task BothPublishersWriteOnlyTheMemoryPackSnapshotAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-payload-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                GameSaveState snapshot = new GameSaveState { SimulatorSaveState = new SimulatorSaveState { ClockTime = 42 } };
                byte[] payload = MemoryPackSerializer.Serialize(snapshot);
                string path = Path.Combine(directory.FullName, "manual" + FileNameExtensions.SaveFile);
                string boundPath = Path.Combine(directory.FullName, "bound" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(path, snapshot, token).ConfigureAwait(false);
                byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(boundPath, snapshot, token).ConfigureAwait(false);

                Assert.AreSequenceEqual(payload, await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(payload, await File.ReadAllBytesAsync(boundPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(SHA256.HashData(payload), digest);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task SaveWithoutEndMarkerIsRejectedAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-empty-save-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "empty" + FileNameExtensions.SaveFile);
                await File.WriteAllBytesAsync(path, [0], token).ConfigureAwait(false);

                InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => GameSaveFile.ReadAsync(path, token)).ConfigureAwait(false);
                Assert.Contains("end marker", failure.Message);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PublishedSaveRoundTripsThroughSavePackWithoutJournalAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-timeline-save-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string savePath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string timelinePath = Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile);
                string packPath = Path.Combine(directory.FullName, "export" + FileNameExtensions.SavePackFile);
                GameSaveState snapshot = new GameSaveState { SimulatorSaveState = new SimulatorSaveState { ClockTime = 42 } };
                Guid sessionId = Guid.Parse("f25fe0fd-0664-4c30-8eee-e019fe5bf68d");

                await GameSaveFile.PublishNewAsync(savePath, snapshot, token).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(timelinePath));
                await GameSaveFile.PublishTimelineLinkAsync(savePath, sessionId, token).ConfigureAwait(false);

                byte[] link = await File.ReadAllBytesAsync(timelinePath, token).ConfigureAwait(false);
                Assert.HasCount(22, link);
                Assert.AreSequenceEqual("FTSTL1"u8.ToArray(), link[..6]);
                Assert.AreEqual(sessionId, new Guid(link.AsSpan(6)));
                Assert.HasCount(2, directory.GetFiles());

                await SavePackFile.ExportAsync(packPath, savePath, token).ConfigureAwait(false);
                string destination = directory.CreateSubdirectory("import").FullName;
                await SavePackFile.ImportAsync(packPath, destination, token).ConfigureAwait(false);
                string importedSavePath = Path.Combine(destination, "checkpoint" + FileNameExtensions.SaveFile);
                string importedLinkPath = Path.ChangeExtension(importedSavePath, FileNameExtensions.TimelineFile);
                Assert.AreSequenceEqual(link, await File.ReadAllBytesAsync(importedLinkPath, token).ConfigureAwait(false));
                await AssertReadableCheckpointAsync(importedSavePath, token).ConfigureAwait(false);
                string importedPortable = Path.ChangeExtension(importedSavePath, FileNameExtensions.JournalReplayFile);
                string importedReplay = Path.ChangeExtension(importedSavePath, FileNameExtensions.ReplayFile);
                await File.WriteAllBytesAsync(importedPortable, [1], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(importedReplay, [1], token).ConfigureAwait(false);
                File.Delete(timelinePath);
                await SavePackFile.ExportAsync(packPath, savePath, token).ConfigureAwait(false);
                using (FileStream openSave = File.Open(importedSavePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SavePackFile.ImportAsync(packPath, destination, token)).ConfigureAwait(false);
                    Assert.IsTrue(File.Exists(importedLinkPath));
                    Assert.IsTrue(File.Exists(importedPortable));
                    Assert.IsTrue(File.Exists(importedReplay));
                }
                await SavePackFile.ImportAsync(packPath, destination, token).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(importedLinkPath));
                Assert.IsFalse(File.Exists(importedPortable));
                Assert.IsFalse(File.Exists(importedReplay));
                await AssertReadableCheckpointAsync(importedSavePath, token).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PreCanceledSavePackTransfersLeaveExistingFilesUntouchedAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-cancel-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                CancellationToken canceled = new CancellationToken(true);
                string savePath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string packPath = Path.ChangeExtension(savePath, FileNameExtensions.SavePackFile);
                await File.WriteAllBytesAsync(savePath, new byte[] { 1 }, token).ConfigureAwait(false);
                await SavePackFile.ExportAsync(packPath, savePath, token).ConfigureAwait(false);
                byte[] originalPack = await File.ReadAllBytesAsync(packPath, token).ConfigureAwait(false);

                await File.WriteAllBytesAsync(savePath, new byte[] { 2 }, token).ConfigureAwait(false);
                await Assert.ThrowsAsync<OperationCanceledException>(() => SavePackFile.ExportAsync(packPath, savePath, canceled)).ConfigureAwait(false);
                await Assert.ThrowsAsync<OperationCanceledException>(() => SavePackFile.ImportAsync(packPath, directory.FullName, canceled)).ConfigureAwait(false);

                Assert.AreSequenceEqual(originalPack, await File.ReadAllBytesAsync(packPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(new byte[] { 2 }, await File.ReadAllBytesAsync(savePath, token).ConfigureAwait(false));
                Assert.HasCount(2, directory.GetFiles());
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task FailedPublicationsPreserveExistingCheckpointAndLeaveNoStagingFilesAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-timeline-failure-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string savePath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string canceledPath = Path.Combine(directory.FullName, "canceled" + FileNameExtensions.SaveFile);
                GameSaveState snapshot = new GameSaveState { SimulatorSaveState = new SimulatorSaveState { ClockTime = 42 } };
                await GameSaveFile.PublishNewAsync(savePath, snapshot, token).ConfigureAwait(false);

                GameSaveState replacement = new GameSaveState { SimulatorSaveState = new SimulatorSaveState { ClockTime = 99 } };
                await Assert.ThrowsAsync<IOException>(() => GameSaveFile.PublishNewAsync(savePath, replacement, token)).ConfigureAwait(false);
                await Assert.ThrowsAsync<OperationCanceledException>(() => GameSaveFile.PublishNewAsync(canceledPath, snapshot, new CancellationToken(true))).ConfigureAwait(false);
                Assert.HasCount(1, directory.GetFiles());
                await AssertReadableCheckpointAsync(savePath, token).ConfigureAwait(false);

                Guid sessionId = Guid.NewGuid();
                await GameSaveFile.PublishTimelineLinkAsync(savePath, sessionId, token).ConfigureAwait(false);
                await Assert.ThrowsAsync<IOException>(() => GameSaveFile.PublishTimelineLinkAsync(savePath, Guid.NewGuid(), token)).ConfigureAwait(false);
                byte[] link = await File.ReadAllBytesAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), token).ConfigureAwait(false);
                Assert.AreEqual(sessionId, new Guid(link.AsSpan(6)));
                Assert.HasCount(2, directory.GetFiles());
                await AssertReadableCheckpointAsync(savePath, token).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task DiscoversLocalExactReplayProfilesWithoutOpeningSaveOrJournalAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-local-replay-catalog-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DirectoryInfo recovery = directory.CreateSubdirectory("Recovery");
                Guid sessionId = Guid.NewGuid();
                DirectoryInfo origin = recovery.CreateSubdirectory(sessionId.ToString("N"));
                ProfileSelectionsModel selections = new ProfileSelectionsModel { ActivityType = ActivityType.Explorer, FolderName = "Test content" };
                byte[] metadata = RecoveryBaselineHeaderCodec.Encode(sessionId, selections, "Recording profile", "Route", "Path", "Consist");
                await File.WriteAllBytesAsync(Path.Combine(origin.FullName, "0001.baseline"), metadata, token).ConfigureAwait(false);
                string journal = Path.Combine(origin.FullName, "0001.journal");
                string exact = Path.Combine(directory.FullName, "exact" + FileNameExtensions.SaveFile);
                string associationOnly = Path.Combine(directory.FullName, "association" + FileNameExtensions.SaveFile);
                string unavailable = Path.Combine(directory.FullName, "unavailable" + FileNameExtensions.SaveFile);
                string corrupt = Path.Combine(directory.FullName, "corrupt" + FileNameExtensions.SaveFile);
                Guid checkpointId = Guid.NewGuid();
                await File.WriteAllBytesAsync(journal, [0], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(exact, [0], token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(exact, sessionId, checkpointId, new byte[32], token).ConfigureAwait(false);
                await GameSaveFile.PublishTimelineLinkAsync(associationOnly, sessionId, token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(unavailable, Guid.NewGuid(), Guid.NewGuid(), new byte[32], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.ChangeExtension(corrupt, FileNameExtensions.TimelineFile), [0], token).ConfigureAwait(false);

                using (FileStream lockedSave = File.Open(exact, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    using (FileStream lockedJournal = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)> result = await SaveTimelineCatalog.DiscoverLocalReplayCheckpointsAsync(
                            [associationOnly, corrupt, unavailable, exact], recovery.FullName, token).ConfigureAwait(false);
                        Assert.HasCount(1, result);
                        Assert.AreEqual((sessionId, checkpointId, "Recording profile"), result[exact]);
                    }
                }
                File.Delete(journal);
                Assert.IsEmpty(await SaveTimelineCatalog.DiscoverLocalReplayCheckpointsAsync([exact], recovery.FullName, token).ConfigureAwait(false));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ResolvesLatestAndExplicitSavesWithoutMixingManualReplayCheckpointsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-launch-layout-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                Assert.ThrowsExactly<FileNotFoundException>(() => SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: false));
                DirectoryInfo dedicated = directory.CreateSubdirectory("Saves");
                DirectoryInfo external = directory.CreateSubdirectory("External");
                string rootSave = Path.Combine(directory.FullName, "checkpoint.save");
                string dedicatedSave = Path.Combine(dedicated.FullName, "checkpoint.save");
                string externalSave = Path.Combine(external.FullName, "checkpoint.save");
                await File.WriteAllBytesAsync(rootSave, [1], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(dedicatedSave, [2], token).ConfigureAwait(false);
                File.SetLastWriteTimeUtc(rootSave, DateTime.UnixEpoch.AddMinutes(1));
                File.SetLastWriteTimeUtc(dedicatedSave, DateTime.UnixEpoch.AddMinutes(2));

                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: false));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: true));
                File.SetLastWriteTimeUtc(dedicatedSave, File.GetLastWriteTimeUtc(rootSave));
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: true));
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, "checkpoint", includeDedicatedFolder: true));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, Path.Combine("Saves", "checkpoint"), includeDedicatedFolder: false));
                Assert.AreEqual(externalSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, externalSave, includeDedicatedFolder: false));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(dedicated.FullName, "target.save"), "checkpoint"));
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(directory.FullName, "target.save"), "checkpoint"));
                Assert.AreEqual(externalSave, SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(external.FullName, "target.save"), "checkpoint"));

                Guid sessionId = Guid.NewGuid();
                await GameSaveFile.PublishTimelineLinkAsync(rootSave, sessionId, token).ConfigureAwait(false);
                await GameSaveFile.PublishTimelineLinkAsync(dedicatedSave, sessionId, token).ConfigureAwait(false);
                await GameSaveFile.PublishTimelineLinkAsync(externalSave, sessionId, token).ConfigureAwait(false);
                string[] expectedManagedLinks = [Path.ChangeExtension(rootSave, FileNameExtensions.TimelineFile), Path.ChangeExtension(dedicatedSave, FileNameExtensions.TimelineFile)];
                Assert.AreSequenceEqual(expectedManagedLinks, SaveFileResolver.EnumeratePreviousSaveLinks(rootSave, directory.FullName));
                Assert.AreSequenceEqual(expectedManagedLinks.Reverse(), SaveFileResolver.EnumeratePreviousSaveLinks(dedicatedSave, directory.FullName));
                Assert.AreSequenceEqual(new[] { Path.ChangeExtension(externalSave, FileNameExtensions.TimelineFile) }, SaveFileResolver.EnumeratePreviousSaveLinks(externalSave, directory.FullName));

                File.Delete(rootSave);
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, "checkpoint.save", includeDedicatedFolder: false));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, "checkpoint.save", includeDedicatedFolder: true));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task DiscoversBothSaveLayoutsWithoutMixingSameStemCompanionsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mixed-save-layout-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DirectoryInfo dedicated = directory.CreateSubdirectory("Saves");
                DirectoryInfo nested = dedicated.CreateSubdirectory("Nested");
                string leaf = "route.v2 checkpoint" + FileNameExtensions.SaveFile;
                string rootSave = Path.Combine(directory.FullName, leaf);
                string dedicatedSave = Path.Combine(dedicated.FullName, leaf);
                string nestedSave = Path.Combine(nested.FullName, leaf);
                GameSaveState snapshot = new GameSaveState { SimulatorSaveState = new SimulatorSaveState { ClockTime = 42 } };
                await GameSaveFile.PublishNewAsync(rootSave, snapshot, token).ConfigureAwait(false);
                await GameSaveFile.PublishNewAsync(dedicatedSave, snapshot, token).ConfigureAwait(false);
                await GameSaveFile.PublishNewAsync(nestedSave, snapshot, token).ConfigureAwait(false);
                Guid sessionId = Guid.NewGuid();
                DirectoryInfo recovery = directory.CreateSubdirectory("Recovery");
                DirectoryInfo session = recovery.CreateSubdirectory(sessionId.ToString("N"));
                byte[] baseline = [.. RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), .. new byte[33]];
                await File.WriteAllBytesAsync(Path.Combine(session.FullName, "0001.baseline"), baseline, token).ConfigureAwait(false);
                string journal = Path.Combine(session.FullName, "0001.journal");
                await File.WriteAllBytesAsync(journal, [1], token).ConfigureAwait(false);
                ImmutableArray<RecoveryCandidate> candidates = RecoveryCatalog.DiscoverCandidates(recovery.FullName);
                Assert.HasCount(1, candidates);
                await GameSaveFile.PublishTimelineLinkAsync(dedicatedSave, sessionId, token).ConfigureAwait(false);
                await GameSaveFile.PublishTimelineLinkAsync(nestedSave, sessionId, token).ConfigureAwait(false);

                Assert.AreSequenceEqual(new[] { rootSave }, SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route.v2", includeDedicatedFolder: false));
                Assert.AreSequenceEqual(new[] { rootSave, dedicatedSave }, SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route.v2", includeDedicatedFolder: true));
                Assert.IsEmpty(SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route.v3", includeDedicatedFolder: true));
                Assert.IsEmpty(await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, token).ConfigureAwait(false));
                using (FileStream lockedSave = File.Open(dedicatedSave, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    ILookup<Guid, SaveTimelineCheckpoint> result = await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, includeDedicatedFolder: true, token).ConfigureAwait(false);
                    Assert.AreSequenceEqual(new[] { dedicatedSave }, result[sessionId].Select(checkpoint => checkpoint.SavePath));
                }

                using (FileStream activeJournal = File.Open(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    ImmutableArray<RecoveryCandidate> inactiveSessions = RecoveryCatalog.DiscoverCandidates(recovery.FullName);
                    Assert.IsEmpty(inactiveSessions);
                    Assert.IsEmpty(await SaveTimelineCatalog.DiscoverAsync(directory.FullName, inactiveSessions, includeDedicatedFolder: true, token).ConfigureAwait(false));
                }

                // A link without its own snapshot must not attach to the same stem in the other layout.
                File.Delete(dedicatedSave);
                Assert.IsEmpty(await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, includeDedicatedFolder: true, token).ConfigureAwait(false));
                File.Delete(Path.ChangeExtension(dedicatedSave, FileNameExtensions.TimelineFile));
                await GameSaveFile.PublishNewAsync(dedicatedSave, snapshot, token).ConfigureAwait(false);
                await AssertReadableCheckpointAsync(rootSave, token).ConfigureAwait(false);
                await AssertReadableCheckpointAsync(dedicatedSave, token).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task DiscoversPinnedCandidatesWithoutOpeningSavePayloadsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-timeline-catalog-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DirectoryInfo recovery = directory.CreateSubdirectory("Recovery");
                Guid sessionId = Guid.NewGuid();
                Guid missingSessionId = Guid.NewGuid();
                DirectoryInfo session = recovery.CreateSubdirectory(sessionId.ToString("N"));
                // Discovery checks framing only; the fixture is not used to restore a journal.
                byte[] baseline = [.. RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), .. new byte[33]];
                await File.WriteAllBytesAsync(Path.Combine(session.FullName, "0001.baseline"), baseline, token).ConfigureAwait(false);
                string journalPath = Path.Combine(session.FullName, "0001.journal");
                await File.WriteAllBytesAsync(journalPath, [1], token).ConfigureAwait(false);
                ImmutableArray<RecoveryCandidate> candidates = RecoveryCatalog.DiscoverCandidates(recovery.FullName);
                Assert.HasCount(1, candidates);

                string older = await PublishCheckpointAsync("older", sessionId, 1, ActivityType.Explorer).ConfigureAwait(false);
                string newer = await PublishCheckpointAsync("newer", sessionId, 2, ActivityType.Explorer).ConfigureAwait(false);
                File.Delete(Path.ChangeExtension(newer, FileNameExtensions.TimelineFile));
                // Discovery checks the sidecar shape, not the digest or whether the marker exists in the journal.
                await GameSaveFile.PublishMarkerTimelineLinkAsync(newer, sessionId, Guid.NewGuid(), new byte[32], token).ConfigureAwait(false);
                await PublishCheckpointAsync("unmatched-run", missingSessionId, 4, ActivityType.Explorer).ConfigureAwait(false);
                string corruptLink = await PublishCheckpointAsync("corrupt-link", sessionId, 5, ActivityType.Explorer).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.ChangeExtension(corruptLink, FileNameExtensions.TimelineFile), new byte[22], token).ConfigureAwait(false);
                string missingSnapshot = await PublishCheckpointAsync("missing-snapshot", sessionId, 6, ActivityType.Explorer).ConfigureAwait(false);
                File.Delete(missingSnapshot);
                string corruptSnapshot = await PublishCheckpointAsync("corrupt-snapshot", sessionId, 7, ActivityType.Explorer).ConfigureAwait(false);
                await File.WriteAllBytesAsync(corruptSnapshot, [0], token).ConfigureAwait(false);
                File.SetLastWriteTimeUtc(corruptSnapshot, DateTime.UnixEpoch.AddSeconds(7));
                string emptySnapshot = await PublishCheckpointAsync("empty-snapshot", sessionId, 8, ActivityType.Explorer).ConfigureAwait(false);
                await File.WriteAllBytesAsync(emptySnapshot, [], token).ConfigureAwait(false);

                ILookup<Guid, SaveTimelineCheckpoint> result;
                using (FileStream lockedSave = File.Open(newer, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    result = await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, token).ConfigureAwait(false);
                    Assert.AreSequenceEqual(new[] { corruptSnapshot, newer, older }, result[sessionId].Select(checkpoint => checkpoint.SavePath));
                    Assert.AreSequenceEqual(expected, result[sessionId].Select(checkpoint => checkpoint.HasMarkerLink));
                    Assert.IsEmpty(result[missingSessionId]);
                }
                File.Delete(journalPath);
                result = await SaveTimelineCatalog.DiscoverAsync(directory.FullName, RecoveryCatalog.DiscoverCandidates(recovery.FullName), token).ConfigureAwait(false);
                Assert.IsEmpty(result);
                await AssertReadableCheckpointAsync(newer, token).ConfigureAwait(false);

                async Task<string> PublishCheckpointAsync(string name, Guid id, int order, ActivityType mode)
                {
                    string path = Path.Combine(directory.FullName, name + FileNameExtensions.SaveFile);
                    GameSaveState snapshot = new GameSaveState
                    {
                        RealSaveTime = DateTime.UnixEpoch.AddSeconds(order),
                        SimulatorSaveState = new SimulatorSaveState { ClockTime = 42 },
                        ViewerSaveState = new ViewerSaveState(),
                        ProfileSelections = new ProfileSelectionsModel { ActivityType = mode },
                    };
                    await GameSaveFile.PublishNewAsync(path, snapshot, token).ConfigureAwait(false);
                    File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(order));
                    await GameSaveFile.PublishTimelineLinkAsync(path, id, token).ConfigureAwait(false);
                    return path;
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static async Task AssertReadableCheckpointAsync(string path, CancellationToken token)
        {
            GameSaveState restored = await GameSaveFile.ReadAsync(path, token).ConfigureAwait(false);
            Assert.IsTrue(restored.Valid);
            Assert.AreEqual(42d, restored.SimulatorSaveState.ClockTime);
        }
    }
}