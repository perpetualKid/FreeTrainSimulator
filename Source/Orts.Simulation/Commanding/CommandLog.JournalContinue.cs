using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private static readonly byte[] continueSnapshotSignature = RecoveryCatalog.ContinueSnapshotSignature.ToArray();

        /// <summary>Drains and publishes an exact continuation for an explicit quit under exclusive simulation and viewer access.</summary>
        public async Task PublishCleanJournalCloseAsync(CommandJournalRecording current, string folder, Func<ValueTask<ViewerSaveState>> captureViewer)
        {
            ArgumentNullException.ThrowIfNull(current, nameof(current));
            ArgumentNullException.ThrowIfNull(captureViewer, nameof(captureViewer));

            PeriodicCommandJournal journal = periodicCommandJournal;
            if (!ReferenceEquals(current, commandJournalRecording) || !current.RecordingActive || commandJournalSelections == null
                || !JournalSegmentBaseline.IsExploreMode(commandJournalSelections.ActivityType) || periodicNativeClock.HasValue || ReplayOwnsInput
                || !Guid.TryParseExact(Path.GetFileName(folder), "N", out Guid sessionId) || journal.SessionId != sessionId)
                throw new InvalidOperationException("Only the active local Explore journal can publish a clean close.");

            MSTSLocomotive locomotive = GetIdleBrakeJournalTarget(true, true);
            RequireSnapshotReadyJournalCabControls(locomotive);
            RequireAdhesionJournalCutReady();
            double clock = Simulator.ClockTime;
            CommandJournalDrainResult drain = await current.StopAsync().ConfigureAwait(false);
            if (!drain.CompletedCleanly)
                throw new IOException("The journal did not drain cleanly on Quit.");

            (JournalPredecessor boundary, _) = journal.GetDrainedBoundary(PeriodicCommitClock);
            int segmentCount = RecoveryCatalog.DiscoverSessionPairs(folder).Length;
            (JournalSegmentBaseline baseline, _) = await CaptureJournalBaselineAsync(sessionId, boundary.BaselineId, commandJournalSelections, true, false, false).ConfigureAwait(false);
            ViewerSaveState viewer = await captureViewer().ConfigureAwait(false);
            if (viewer == null || baseline.ClockTime != clock || Simulator.ClockTime != clock || Simulator.GameTime != baseline.GameTime)
                throw new InvalidOperationException("The final viewer and simulator snapshots were not captured at the drained boundary.");

            JournalContinueSnapshot close = new JournalContinueSnapshot
            {
                Baseline = baseline,
                Viewer = viewer,
                SegmentCount = segmentCount,
                BatchNumber = boundary.BatchNumber,
                InputSequence = boundary.InputSequence,
                GameSpeed = Simulator.GameSpeed,
            };
            byte[] historyDigest = await HashValidatedContinueHistoryAsync(folder, sessionId, close, CancellationToken.None).ConfigureAwait(false);
            byte[] payload = JournalSnapshotFile.Freeze(close with { HistoryDigest = [.. historyDigest] });
            await JournalSnapshotFile.PublishAsync(Path.Combine(folder, RecoveryCatalog.ContinueSnapshotName), continueSnapshotSignature, payload, false, CancellationToken.None).ConfigureAwait(false);
            await JournalSnapshotFile.PublishAsync(Path.Combine(folder, RecoveryCatalog.CleanCloseName), RecoveryCatalog.CleanCloseSignature.ToArray(),
                SHA256.HashData(payload), false, CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>Validates an inactive clean-close session and restores its final native simulator and viewer snapshots without replay.</summary>
        public static async Task<(Simulator Simulator, ViewerSaveState Viewer)> ContinueCommandJournalAsync(string folder, string profileName, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator, nameof(initializeSimulator));

            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (!Guid.TryParseExact(Path.GetFileName(folder), "N", out Guid sessionId) || sessionId == Guid.Empty)
                throw new InvalidDataException("Continue requires a recovery session folder.");

            RecoverySummary summary = await RecoveryCatalog.ReadSessionSummaryAsync(folder, cancellationToken).ConfigureAwait(false);
            if (summary?.Mode is not (ActivityType.Explorer or ActivityType.ExploreActivity) || string.IsNullOrWhiteSpace(summary.ProfileName)
                || !string.Equals(summary.ProfileName, profileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Continue requires the original recording profile.");

            byte[] digest = RecoveryCatalog.ReadCleanCloseDigest(folder);
            string snapshotPath = Path.Combine(folder, RecoveryCatalog.ContinueSnapshotName);
            if ((File.GetAttributes(snapshotPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Unexpected reparse point at the Continue snapshot.");
            JournalContinueSnapshot close = await JournalSnapshotFile.ReadAsync<JournalContinueSnapshot>(snapshotPath,
                continueSnapshotSignature, digest, cancellationToken).ConfigureAwait(false);
            if (close.Baseline?.SessionId != sessionId || close.Baseline.Snapshot?.ClockTime != close.Baseline.ClockTime || close.Viewer == null
                || !float.IsFinite(close.GameSpeed) || close.GameSpeed <= 0 || close.HistoryDigest.IsDefaultOrEmpty)
                throw new InvalidDataException("Invalid Continue snapshot or session identity.");

            byte[] historyDigest = await HashValidatedContinueHistoryAsync(folder, sessionId, close, cancellationToken).ConfigureAwait(false);
            if (!close.HistoryDigest.AsSpan().SequenceEqual(historyDigest))
                throw new InvalidDataException("The retained recovery history does not match the clean close.");

            Simulator simulator = await RestoreJournalSegmentBaselineAsync(close.Baseline, close.Baseline.Snapshot, initializeSimulator, cancellationToken).ConfigureAwait(false);
            simulator.GamePaused = true;
            simulator.GameSpeed = close.GameSpeed;
            simulator.Log.MarkReplayHistoryUnavailable();
            return (simulator, close.Viewer);
        }

        private static async Task<byte[]> HashValidatedContinueHistoryAsync(string folder, Guid sessionId, JournalContinueSnapshot close, CancellationToken cancellationToken)
        {
            List<FileStream> baselineLocks = [];
            using (IncrementalHash historyHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                try
                {
                    using (await ReadValidatedJournalPrefixAsync(RecoveryCatalog.DiscoverSessionPairs(folder), 0, null, sessionId, 1, null, null,
                        false, false, null, baselineLocks, false, null, close, historyHash, cancellationToken).ConfigureAwait(false))
                    {
                        return historyHash.GetHashAndReset();
                    }
                }
                finally
                {
                    foreach (FileStream baselineLock in baselineLocks)
                        await baselineLock.DisposeAsync().ConfigureAwait(false);
                }
            }

        }
    }
}