using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task RecoverySummaryReadsOnlyTheBaselineHeaderAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RecoverySummaryReadsOnlyTheBaselineHeaderAsync), [], TestContext).ConfigureAwait(false))
                return;

            const int signatureLength = 8;
            const int prefixLength = signatureLength + sizeof(int);
            CancellationToken token = TestContext.CancellationToken;
            string directory = Path.Combine(Environment.CurrentDirectory, "TestResults", $"journal-summary-{Guid.NewGuid():N}");
            Guid sessionId = Guid.NewGuid();
            Guid branchId = Guid.NewGuid();
            string rootFolder = Directory.CreateDirectory(Path.Combine(directory, sessionId.ToString("N"))).FullName;
            string branchFolder = Directory.CreateDirectory(Path.Combine(directory, branchId.ToString("N"))).FullName;
            (string JournalPath, string BaselinePath) root = RetainedPair(rootFolder, "0001");
            (string JournalPath, string BaselinePath) tip = RetainedPair(rootFolder, "0002");
            (string JournalPath, string BaselinePath) branch = RetainedPair(branchFolder, "0001");
            CommandJournalRecording recording = null;
            CommandJournalRecording branchRecording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);
                selections.StartTime = new TimeOnly(7, 28, 15);
                selections.Season = SeasonType.Winter;
                selections.Weather = WeatherType.Snow;
                live.InitializeDrivingSession(selections, null);
                Assert.AreNotEqual(Guid.Empty, live.DrivingSession.SessionId);
                Assert.AreNotEqual(sessionId, live.DrivingSession.SessionId);
                Assert.AreEqual(selections.PathId, live.DrivingSession.ScenarioId);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                byte[] originalBaseline = await File.ReadAllBytesAsync(root.BaselinePath, token).ConfigureAwait(false);
                Assert.AreSequenceEqual("FTSBASE4"u8.ToArray(), originalBaseline[..signatureLength]);
                int headerLength = BinaryPrimitives.ReadInt32LittleEndian(originalBaseline.AsSpan(signatureLength));
                Assert.IsTrue(headerLength is > 0 and <= 8192);

                live.Update(0.25);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                live.Update(0.25);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                byte[] successor = await File.ReadAllBytesAsync(tip.BaselinePath, token).ConfigureAwait(false);
                Assert.AreEqual(0, BinaryPrimitives.ReadInt32LittleEndian(successor.AsSpan(signatureLength)));
                Assert.AreSequenceEqual(originalBaseline, await File.ReadAllBytesAsync(root.BaselinePath, token).ConfigureAwait(false));

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([root, tip], 0, (launch, cancellationToken) => InitializeRetainedRecoveryAsync(live, launch, cancellationToken), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.AreEqual(live.DrivingSession, recovered.DrivingSession);
                branchRecording = await recovered.Log.BranchRecoveredCommandJournalAsync(branch.JournalPath, branch.BaselinePath, branchId, token).ConfigureAwait(false);
                Assert.IsTrue((await branchRecording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                Assert.IsEmpty(Directory.GetFiles(rootFolder, "*.summary"));
                Assert.IsEmpty(Directory.GetFiles(branchFolder, "*.summary"));

                ImmutableArray<RecoveryCandidate> candidates = RecoveryCatalog.DiscoverCandidates(directory);
                Assert.HasCount(2, candidates);
                RecoveryCandidate rootCandidate = candidates.Single(candidate => candidate.FolderPath == rootFolder);
                RecoveryCandidate branchCandidate = candidates.Single(candidate => candidate.FolderPath == branchFolder);
                RecoverySummary branchSummary = await RecoveryCatalog.ReadSummaryAsync(branchCandidate, token).ConfigureAwait(false);
                Assert.IsNotNull(branchSummary);
                Assert.AreEqual(selections.FolderName, branchSummary.ContentFolderName);
                AssertOriginalSelections(branchSummary);

                // Leave only the header: browsing still works, but restore must reject the absent snapshot.
                await File.WriteAllBytesAsync(root.BaselinePath, originalBaseline.AsMemory(0, prefixLength + headerLength), token).ConfigureAwait(false);
                RecoverySummary summary = await RecoveryCatalog.ReadSummaryAsync(rootCandidate, token).ConfigureAwait(false);
                Assert.IsNotNull(summary);
                Assert.AreEqual(selections.FolderName, summary.ContentFolderName);
                Assert.AreEqual(live.RouteModel.Name, summary.RouteName);
                Assert.AreEqual(live.PlayerPath.Name, summary.PathName);
                Assert.AreEqual("Synthetic bridge engine", summary.ConsistName);
                AssertOriginalSelections(summary);
                Assert.AreEqual(summary, await RecoveryCatalog.ReadSummaryAsync(rootCandidate, token).ConfigureAwait(false));
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.RecoverCommandJournalAsync([root, tip], 0, (_, _) => throw new AssertFailedException("Recovery initialized content without a snapshot."), token)).ConfigureAwait(false);

                File.Copy(branch.BaselinePath, root.BaselinePath, overwrite: true);
                Assert.IsNull(await RecoveryCatalog.ReadSummaryAsync(rootCandidate, token).ConfigureAwait(false));
                byte[] modifiedBaseline = (byte[])originalBaseline.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(modifiedBaseline.AsSpan(signatureLength), 8193);
                await File.WriteAllBytesAsync(root.BaselinePath, modifiedBaseline, token).ConfigureAwait(false);
                Assert.IsNull(await RecoveryCatalog.ReadSummaryAsync(rootCandidate, token).ConfigureAwait(false));

                // An invalid MemoryPack object header must not prevent restoring a valid snapshot.
                modifiedBaseline = (byte[])originalBaseline.Clone();
                modifiedBaseline[prefixLength] = byte.MaxValue;
                await File.WriteAllBytesAsync(root.BaselinePath, modifiedBaseline, token).ConfigureAwait(false);
                Assert.IsNull(await RecoveryCatalog.ReadSummaryAsync(rootCandidate, token).ConfigureAwait(false));
                Assert.AreEqual(rootFolder, RecoveryCatalog.DiscoverCandidates(directory).Single(candidate => candidate.FolderPath == rootFolder).FolderPath);

                (Simulation restoredWithoutSummary, _) = await CommandLog.RecoverCommandJournalAsync(RecoveryCatalog.DiscoverSessionPairs(rootFolder), 0, (launch, cancellationToken) => InitializeRetainedRecoveryAsync(live, launch, cancellationToken), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(restoredWithoutSummary, token).ConfigureAwait(false);
                Assert.IsTrue(restoredWithoutSummary.Log.ReplayCutoff);
                Assert.AreEqual(live.DrivingSession, restoredWithoutSummary.DrivingSession);

                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    await cancellation.CancelAsync().ConfigureAwait(false);
                    await Assert.ThrowsAsync<OperationCanceledException>(() => RecoveryCatalog.ReadSummaryAsync(rootCandidate, cancellation.Token)).ConfigureAwait(false);
                }

                void AssertOriginalSelections(RecoverySummary actual)
                {
                    Assert.AreEqual(selections.StartTime, actual.StartTime);
                    Assert.AreEqual(selections.Season, actual.Season);
                    Assert.AreEqual(selections.Weather, actual.Weather);
                    Assert.AreEqual(live.DrivingSession, actual.DrivingSession);
                }
            }
            finally
            {
                if (branchRecording != null)
                    await branchRecording.StopAsync().ConfigureAwait(false);
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}