using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Common;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RecoveryCatalogTests
    {
        private string recoveryFolder;
        public TestContext TestContext { get; set; }

        [TestInitialize]
        public void Initialize()
        {
            recoveryFolder = Path.Combine(AppContext.BaseDirectory, $"RecoveryCandidateTests-{Guid.NewGuid():N}");
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (Directory.Exists(recoveryFolder))
                Directory.Delete(recoveryFolder, true);
        }

        [TestMethod]
        public void MissingRecoveryFolderIsEmptyAndIsNotCreated()
        {
            Assert.IsEmpty(RecoveryCatalog.DiscoverCandidates(recoveryFolder));
            Assert.IsFalse(Directory.Exists(recoveryFolder));
        }

        [TestMethod]
        public void ListsOnlyCompleteSessionsWithLatestJournalWriteTime()
        {
            string earlier = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string later = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string missing = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string gap = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string empty = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string incompatible = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string truncated = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            string nonSession = CreateSessionFolder("not-a-session");

            DateTime earlierWriteUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            DateTime laterWriteUtc = earlierWriteUtc.AddHours(1);
            WritePair(earlier, "0001", earlierWriteUtc);
            WritePair(later, "0001", earlierWriteUtc.AddHours(-1));
            WritePair(later, "0002", laterWriteUtc);
            WritePair(nonSession, "0001", laterWriteUtc);
            WritePair(gap, "0001", laterWriteUtc);
            WritePair(gap, "0003", laterWriteUtc);
            WritePair(incompatible, "0001", laterWriteUtc);
            WritePair(incompatible, "0002", laterWriteUtc);
            File.WriteAllBytes(Path.Combine(incompatible, "0002.baseline"), "FTSBASE3\0\0\0\0"u8.ToArray());
            WritePair(truncated, "0001", laterWriteUtc);
            File.WriteAllBytes(Path.Combine(truncated, "0001.baseline"), RecoveryBaselineHeaderCodec.EncodeWithoutSummary());
            File.WriteAllText(Path.Combine(missing, "0001.journal"), "journal");
            File.WriteAllText(Path.Combine(empty, "0001.journal"), string.Empty);
            File.WriteAllText(Path.Combine(empty, "0001.baseline"), "baseline");

            ImmutableArray<RecoveryCandidate> candidates = RecoveryCatalog.DiscoverCandidates(recoveryFolder);

            Assert.HasCount(2, candidates);
            Assert.AreEqual(earlierWriteUtc, candidates.Single(candidate => candidate.FolderPath == earlier).LastWriteUtc);
            Assert.AreEqual(laterWriteUtc, candidates.Single(candidate => candidate.FolderPath == later).LastWriteUtc);
            Assert.AreEqual("journal", File.ReadAllText(Path.Combine(later, "0002.journal")));
            Assert.AreSequenceEqual(WithSnapshotSpace(RecoveryBaselineHeaderCodec.EncodeWithoutSummary()), File.ReadAllBytes(Path.Combine(later, "0002.baseline")));
        }

        [TestMethod]
        public void DiagnosticsOnlyFolderDoesNotAppearInRecoveryOrTimeline()
        {
            string logOnly = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            File.WriteAllText(Path.Combine(logOnly, "session.log"), "Started without recording.");
            string recorded = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            WritePair(recorded, "0001", DateTime.UtcNow);

            Assert.AreEqual(recorded, RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single().FolderPath);
            Assert.AreEqual(recorded, RecoveryCatalog.DiscoverTimelineCandidates(recoveryFolder).Single().FolderPath);
            Assert.IsFalse(File.Exists(Path.ChangeExtension(logOnly, ".lock")));
        }

        [TestMethod]
        public void ResolvesIndependentRunsInSharedAndFlatFolders()
        {
            string shared = CreateSessionFolder($"2026-12-21_06-11-42Z_{Guid.NewGuid():N}");
            Guid firstId = Guid.NewGuid();
            Guid secondId = Guid.NewGuid();
            Guid flatId = Guid.NewGuid();
            string first = Directory.CreateDirectory(Path.Combine(shared, firstId.ToString("N"))).FullName;
            string second = Directory.CreateDirectory(Path.Combine(shared, secondId.ToString("N"))).FullName;
            string flat = CreateSessionFolder(flatId.ToString("N"));
            WritePair(first, "0001", DateTime.UtcNow);
            WritePair(second, "0001", DateTime.UtcNow);
            WritePair(flat, "0001", DateTime.UtcNow);

            Assert.AreEqual(first, RecoverySessionStorage.ResolveSessionFolder(recoveryFolder, firstId));
            Assert.AreEqual(second, RecoverySessionStorage.ResolveSessionFolder(recoveryFolder, secondId));
            Assert.AreEqual(flat, RecoverySessionStorage.ResolveSessionFolder(recoveryFolder, flatId));
            Assert.IsTrue(RecoverySessionStorage.IsManagedSessionFolder(recoveryFolder, first));
            Assert.IsTrue(RecoverySessionStorage.IsManagedSessionFolder(recoveryFolder, flat));
            using (RecoverySessionLease.AcquireSessionLease(shared, firstId))
            {
                Assert.AreSequenceEqual(new[] { second, flat }, RecoveryCatalog.DiscoverCandidates(recoveryFolder).Select(candidate => candidate.FolderPath).ToArray(), Microsoft.VisualStudio.TestTools.UnitTesting.SequenceOrder.InAnyOrder);
            }
            Assert.HasCount(3, RecoveryCatalog.DiscoverCandidates(recoveryFolder));
        }

        [TestMethod]
        public void ExcludesSessionWhileAnyJournalIsExclusivelyHeld()
        {
            string folder = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            DateTime lastWriteUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            WritePair(folder, "0001", lastWriteUtc);
            string latestJournal = WritePair(folder, "0002", lastWriteUtc);

            using (FileStream writer = File.Open(latestJournal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.IsEmpty(RecoveryCatalog.DiscoverCandidates(recoveryFolder));
            }

            Assert.AreEqual(folder, RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single().FolderPath);
        }

        [TestMethod]
        public void RescanningUsesSnapshotValuesWithoutChangingSessionIdentity()
        {
            string folder = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            DateTime initialWriteUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string journal = WritePair(folder, "0001", initialWriteUtc);

            RecoveryCandidate original = RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single();
            Assert.AreEqual(original, RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single());

            File.SetLastWriteTimeUtc(journal, initialWriteUtc.AddHours(1));
            RecoveryCandidate updated = RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single();
            Assert.AreNotEqual(original, updated);
            Assert.AreEqual(original.FolderPath, updated.FolderPath);
        }

        [TestMethod]
        public void DiscoveryUsesOnlyBoundedLegacyContinuationMetadata()
        {
            string folder = CreateSessionFolder(Guid.NewGuid().ToString("N"));
            DateTime rootWriteUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            string journal = WritePair(folder, "0001", rootWriteUtc);
            string part = journal + ".0000000000000000001.part";
            File.WriteAllText(part, "not journal data");
            File.SetLastWriteTimeUtc(part, rootWriteUtc.AddHours(1));
            string beyondLegacyLimit = journal + ".0000000000000000032.part";
            File.WriteAllText(beyondLegacyLimit, "not journal data");
            File.SetLastWriteTimeUtc(beyondLegacyLimit, rootWriteUtc.AddHours(2));

            RecoveryCandidate candidate = RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single();
            Assert.AreEqual(rootWriteUtc.AddHours(1), candidate.LastWriteUtc);
            Assert.AreEqual(folder, candidate.FolderPath);
        }

        [TestMethod]
        public async Task ReadsTheRecordingProfileWithoutReadingTheSnapshotAsync()
        {
            Guid sessionId = Guid.NewGuid();
            string folder = CreateSessionFolder(sessionId.ToString("N"));
            WritePair(folder, "0001", DateTime.UnixEpoch);
            ProfileSelectionsModel selections = new ProfileSelectionsModel { ActivityType = ActivityType.Explorer, FolderName = "Test content" };
            string baseline = Path.Combine(folder, "0001.baseline");
            byte[] header = RecoveryBaselineHeaderCodec.Encode(sessionId, selections, "Recording profile", "Route", "Path", "Consist");
            await File.WriteAllBytesAsync(baseline, WithSnapshotSpace(header), TestContext.CancellationToken).ConfigureAwait(false);

            RecoveryCandidate candidate = RecoveryCatalog.DiscoverCandidates(recoveryFolder).Single();
            RecoverySummary summary = await RecoveryCatalog.ReadSummaryAsync(candidate, TestContext.CancellationToken).ConfigureAwait(false);

            Assert.IsNotNull(summary);
            Assert.AreEqual("Recording profile", summary.ProfileName);
            Assert.AreEqual(summary, await RecoveryCatalog.ReadSessionSummaryAsync(folder + Path.DirectorySeparatorChar, TestContext.CancellationToken).ConfigureAwait(false));
            await Assert.ThrowsAsync<IOException>(() => RecoveryCatalog.ReadSessionSummaryAsync(Path.Combine(folder, "missing"), TestContext.CancellationToken)).ConfigureAwait(false);
        }

        private string CreateSessionFolder(string name) => Directory.CreateDirectory(Path.Combine(recoveryFolder, name)).FullName;

        private static string WritePair(string folder, string segment, DateTime journalWriteUtc)
        {
            string journal = Path.Combine(folder, $"{segment}.journal");
            File.WriteAllText(journal, "journal");
            File.SetLastWriteTimeUtc(journal, journalWriteUtc);
            File.WriteAllBytes(Path.ChangeExtension(journal, ".baseline"), WithSnapshotSpace(RecoveryBaselineHeaderCodec.EncodeWithoutSummary()));
            return journal;
        }

        private static byte[] WithSnapshotSpace(byte[] header) => [..header, ..new byte[1 + SHA256.HashSizeInBytes]];
    }
}