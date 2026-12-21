using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private ProfileSelectionsModel recoveryBranchSelections;
        public bool JournalTakeoverReady => recoveryBranchSelections != null && journalPlayback != null && (ReplayCutoff || Status == ReplayPlaybackState.Complete);

        /// <summary>Whether the journal still owns acknowledgement of authored Activity popups.</summary>
        public bool AuthoredActivityJournalOwnsPopup => journalPlayback != null && Simulator.ActivityType == ActivityType.Activity;

        /// <summary>Whether the playback endpoint admits an independent recording after live takeover.</summary>
        public bool CanBranchRecoveredCommandJournal => JournalTakeoverReady
            && (JournalSegmentBaseline.IsExploreMode(recoveryBranchSelections.ActivityType)
                || (recoveryBranchSelections.ActivityType == ActivityType.Activity && ReplayCutoff
                    && Simulator.ActivityRun?.AuthoredJournalStateRestorable == true));

        /// <summary>Stages replay through the exact marker bound to the named save, starting at the retained origin.</summary>
        public static Task<Simulator> ReplayBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
            => ReplayBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, portable: false, initializeSimulator, cancellationToken);

        public static async Task<Simulator> ReplayBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, bool portable, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            string portablePath = Path.ChangeExtension(savePath, FileNameExtensions.JournalReplayFile);
            ValidatedJournalPrefix prefix;
            if (portable)
            {
                DirectoryInfo staging = Directory.CreateTempSubdirectory("fts-journal-replay-");
                try
                {
                    (Guid sessionId, bool marker) = await GameSaveFile.ReadTimelineLinkAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), cancellationToken).ConfigureAwait(false);
                    if (!marker)
                        throw new InvalidDataException("A portable replay requires an exact save binding.");
                    string folder = staging.CreateSubdirectory(sessionId.ToString("N")).FullName;
                    await ExtractPortableJournalReplayAsync(portablePath, folder, cancellationToken).ConfigureAwait(false);
                    prefix = await ReadBoundJournalMarkerAsync(savePath, staging.FullName, profileName, requireProfile: true, portable: true,
                        previousSaveLinks: null, export: false, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    DeletePortableStaging(staging);
                }
            }
            else
            {
                prefix = await ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, requireProfile: true, portable: false,
                    previousSaveLinks: null, export: false, cancellationToken).ConfigureAwait(false);
            }
            return await StageValidatedJournalAsync(prefix, exact: true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Reconstructs the previous local save's marker and stages visible playback to the selected save.</summary>
        public static async Task<Simulator> ReplayFromPreviousBoundJournalMarkerAsync(string savePath, string userDataFolder, string recoveryRoot, string profileName,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            IEnumerable<string> previousSaveLinks = SaveFileResolver.EnumeratePreviousSaveLinks(savePath, userDataFolder);
            ValidatedJournalPrefix prefix = await ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, requireProfile: true, portable: false,
                previousSaveLinks, export: false, cancellationToken).ConfigureAwait(false);
            return await StageValidatedJournalAsync(prefix, exact: true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<ValidatedJournalPrefix> ReadBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, bool requireProfile, bool portable,
            IEnumerable<string> previousSaveLinks, bool export, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, GameSaveState snapshot) = await GameSaveFile.ReadMarkerCheckpointAsync(savePath, cancellationToken).ConfigureAwait(false);
            if (!export && await ImportedSaveFolder.ReadAsync(savePath, snapshot.Payload.ProfileSelections?.RouteId, cancellationToken).ConfigureAwait(false) != null)
                throw new InvalidDataException("Journal checkpoint replay is not available for a mapped save import.");
            bool authoredActivity = snapshot.Payload.ProfileSelections?.ActivityType == ActivityType.Activity;
            if (snapshot.Metadata.MultiplayerGame || snapshot.Payload.Viewer == null || snapshot.Payload.ProfileSelections == null
                || !(JournalSegmentBaseline.IsExploreMode(snapshot.Payload.ProfileSelections.ActivityType)
                    || (authoredActivity && !portable && !export && previousSaveLinks == null)))
                throw new InvalidDataException("This save mode does not support the requested checkpoint replay.");

            string sessionFolder = RecoverySessionStorage.ResolveSessionFolder(recoveryRoot, sessionId);
            using FileStream sessionLease = portable || export ? null : RecoverySessionLease.AcquireSessionReadLease(Path.GetDirectoryName(sessionFolder), sessionId);
            RecoverySummary summary = await RecoveryCatalog.ReadOriginSummaryAsync(sessionFolder, cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(summary?.ProfileName) || (requireProfile && !string.Equals(summary.ProfileName, profileName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Checkpoint replay requires the original recording profile.");
            if (authoredActivity != (summary.Mode == ActivityType.Activity))
                throw new InvalidDataException("The checkpoint and journal do not use the same Activity mode.");
            
            Dictionary<Guid, List<string>> savePaths = null;
            if (previousSaveLinks != null)
            {
                savePaths = new Dictionary<Guid, List<string>>();
                foreach (string linkPath in previousSaveLinks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string candidatePath = Path.ChangeExtension(linkPath, FileNameExtensions.SaveFile);
                    if (!File.Exists(candidatePath))
                        continue;
                    try
                    {
                        (Guid candidateSession, Guid candidateMarker) = await GameSaveFile.ReadTimelineMarkerAsync(linkPath, cancellationToken).ConfigureAwait(false);
                        if (candidateSession != sessionId || candidateMarker == Guid.Empty || candidateMarker == checkpointId)
                            continue;
                        if (await ImportedSaveFolder.ReadAsync(candidatePath, snapshot.Payload.ProfileSelections.RouteId, cancellationToken).ConfigureAwait(false) != null)
                            continue;
                        if (!savePaths.TryGetValue(candidateMarker, out List<string> paths))
                            savePaths.Add(candidateMarker, paths = []);
                        paths.Add(candidatePath);
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not read previous-save replay metadata for '{linkPath}': {error.Message}");
                    }
                }
            }
            ValidatedJournalPrefix prefix = await JournalPrefixScanner.ReadMarkerReplayAsync(RecoveryCatalog.DiscoverSessionPrefixPairs(sessionFolder),
                ResolveCommandJournalPair, new JournalPrefixScanner.MarkerReplay
                {
                    CheckpointId = checkpointId,
                    ExpectedSessionId = sessionId,
                    Start = savePaths == null ? JournalPrefixScanner.MarkerStart.Origin : JournalPrefixScanner.MarkerStart.FromPreviousSave(savePaths),
                    ExportPortable = export,
                    RequirePortableEnd = portable,
                }, cancellationToken).ConfigureAwait(false);

            if (snapshot.Payload.Simulator == null || snapshot.Payload.Simulator.ClockTime != prefix.Playback.EndClock)
            {
                prefix.Dispose();
                throw new InvalidDataException("The committed marker clock does not match the bound save.");
            }
            if (authoredActivity && (!JournalSegmentBaseline.SameAuthoredActivity(snapshot.Payload.ProfileSelections, prefix.Baseline.ProfileSelections)
                || !JournalSegmentBaseline.ValidAuthoredActivitySnapshot(snapshot.Payload.Simulator.Activity, prefix.Baseline.Snapshot.Activity.Events.Length)))
            {
                prefix.Dispose();
                throw new InvalidDataException("The bound checkpoint is not a restorable save for the recorded authored Activity.");
            }
            return prefix;
        }

        /// <summary>Stages an explicitly ordered root-to-tip Explore journal chain for replay to an exclusive recovery cutoff.</summary>
        /// <remarks>
        /// Supply inactive, unchanged files and an initializer for a fresh, unstarted simulator. Advance the returned simulator
        /// with normal updates until the log reports <see cref="ReplayPlaybackState.Cutoff"/>. The recovery margin is in simulation seconds,
        /// measured on the journal timeline when it is separate from the route clock.
        /// An incomplete tail is allowed only on the last segment and does not contribute to the committed horizon.
        /// </remarks>
        public static async Task<(Simulator Simulator, bool IncompleteTail)> RecoverCommandJournalAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            using (ValidatedJournalPrefix prefix = await JournalPrefixScanner.ReadRecoveryToCutoffAsync(retainedPairs, ResolveCommandJournalPair,
                recoveryMarginSeconds, cancellationToken).ConfigureAwait(false))
            {
                (Simulator simulator, _) = await TryStageInterimAsync(prefix, exact: false, initializeSimulator, cancellationToken).ConfigureAwait(false);
                simulator ??= await StageValidatedJournalAsync(prefix, exact: false, initializeSimulator, cancellationToken).ConfigureAwait(false);
                return (simulator, prefix.IncompleteTail);
            }
        }

        /// <summary>Replays the original branch through a committed save marker, including earlier inputs at its clock.</summary>
        public static Task<Simulator> ReplayCommandJournalToMarkerAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, Guid checkpointId,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            ReplayCommandJournalToMarkerAsync(retainedPairs, checkpointId, null, initializeSimulator, cancellationToken);

        /// <summary>Stages exact origin replay and verifies the expected identity of the journal when supplied.</summary>
        public static Task<Simulator> ReplayCommandJournalToMarkerAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, Guid checkpointId,
            Guid? expectedSessionId, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            ReplayCommandJournalToMarkerAsync(retainedPairs, checkpointId, expectedSessionId, 1, initializeSimulator, cancellationToken);

        /// <summary>Stages exact marker replay from a compatible retained baseline, numbered from one.</summary>
        public static async Task<Simulator> ReplayCommandJournalToMarkerAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, Guid checkpointId,
            Guid? expectedSessionId, int startSegment, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("Exact journal replay requires a checkpoint ID.", nameof(checkpointId));

            ArgumentNullException.ThrowIfNull(initializeSimulator);
            ValidatedJournalPrefix prefix = await JournalPrefixScanner.ReadMarkerReplayAsync(retainedPairs, ResolveCommandJournalPair,
                new JournalPrefixScanner.MarkerReplay
                {
                    CheckpointId = checkpointId,
                    ExpectedSessionId = expectedSessionId,
                    Start = JournalPrefixScanner.MarkerStart.FromSegment(startSegment),
                }, cancellationToken).ConfigureAwait(false);
            return await StageValidatedJournalAsync(prefix, exact: true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Stages exact replay from an explicitly trusted local handoff, without validating its predecessor history.</summary>
        public static async Task<(Simulator Simulator, long JournalFrameBytes, long SpoolBytes)> ReplayJournalFromTrustedHandoffAsync(
            ImmutableArray<(string JournalPath, string BaselinePath)> suffixPairs, Guid checkpointId, Guid? expectedSessionId,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("Exact journal replay requires a checkpoint ID.", nameof(checkpointId));

            ValidatedJournalPrefix suffix = await JournalPrefixScanner.ReadMarkerReplayAsync(suffixPairs, ResolveCommandJournalPair,
                new JournalPrefixScanner.MarkerReplay
                {
                    CheckpointId = checkpointId,
                    ExpectedSessionId = expectedSessionId,
                    Start = JournalPrefixScanner.MarkerStart.TrustedHandoff,
                }, cancellationToken).ConfigureAwait(false);
            long spoolBytes = suffix.Spool.Position;
            Simulator simulator = await StageValidatedJournalAsync(suffix, exact: true, initializeSimulator, cancellationToken).ConfigureAwait(false);
            return (simulator, suffix.JournalFrameBytes, spoolBytes);
        }

        /// <summary>Stages replay from a bound Explore save at an exact retained handoff to a later committed marker.</summary>
        public static async Task<Simulator> ReplayJournalFromBoundSaveAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            string savePath, Guid checkpointId, Guid? expectedSessionId, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("Exact journal replay requires a checkpoint ID.", nameof(checkpointId));

            (Guid sessionId, Guid startMarker, GameSaveState snapshot) = await GameSaveFile.ReadMarkerCheckpointAsync(savePath, cancellationToken).ConfigureAwait(false);
            if (await ImportedSaveFolder.ReadAsync(savePath, snapshot.Payload.ProfileSelections?.RouteId, cancellationToken).ConfigureAwait(false) != null)
                throw new InvalidDataException("Journal checkpoint replay is not available for a mapped save import.");
            if (expectedSessionId.HasValue && expectedSessionId.Value != sessionId)
                throw new InvalidDataException("The starting and destination saves do not belong to the same journal session.");
            if (snapshot.Metadata.MultiplayerGame || snapshot.Payload.Viewer == null || snapshot.Payload.ProfileSelections == null
                || !JournalSegmentBaseline.IsExploreMode(snapshot.Payload.ProfileSelections.ActivityType))
                throw new InvalidDataException("A pinned replay start requires a single-player Explore save.");

            ValidatedJournalPrefix prefix = await JournalPrefixScanner.ReadMarkerReplayAsync(retainedPairs, ResolveCommandJournalPair,
                new JournalPrefixScanner.MarkerReplay
                {
                    CheckpointId = checkpointId,
                    ExpectedSessionId = sessionId,
                    Start = JournalPrefixScanner.MarkerStart.FromPinnedMarker(startMarker),
                }, cancellationToken).ConfigureAwait(false);
            using (prefix)
            {
                JournalSegmentBaseline baseline = prefix.Baseline;
                // This is a conservative same-version equality gate, not a canonical snapshot hash.
                if (snapshot.Metadata.GameTime != baseline.GameTime || snapshot.Payload.Simulator == null || snapshot.Payload.Simulator.ClockTime != baseline.ClockTime
                    || !string.Equals(snapshot.Metadata.Path, baseline.PathName, StringComparison.OrdinalIgnoreCase)
                    || !snapshot.Metadata.InitialLocation.Equals(baseline.InitialLocation)
                    || JournalSegmentBaseline.DetachSelections(snapshot.Payload.ProfileSelections) != baseline.ProfileSelections
                    || !MemoryPackSerializer.Serialize(snapshot.Payload.Simulator).AsSpan().SequenceEqual(MemoryPackSerializer.Serialize(baseline.Snapshot)))
                    throw new InvalidDataException("The starting save does not match the retained handoff snapshot.");

                return await StageValidatedJournalAsync(prefix, exact: true, initializeSimulator, snapshot.Payload.Simulator, cancellationToken).ConfigureAwait(false);
            }
        }

        private static Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            StageValidatedJournalAsync(prefix, exact, initializeSimulator, prefix.Baseline.Snapshot, cancellationToken);

        private static async Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator,
            SimulatorSaveState snapshot, CancellationToken cancellationToken) =>
            await StageValidatedJournalAsync(prefix, exact, initializeSimulator, snapshot, interimBaseline: null, interimStart: null, restored: null, cancellationToken).ConfigureAwait(false);

        private static async Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator,
            SimulatorSaveState snapshot, JournalSegmentBaseline interimBaseline, InterimReplayStart interimStart, Simulator restored, CancellationToken cancellationToken)
        {
            using (interimBaseline == null ? prefix : null)
            {
                JournalSegmentBaseline baseline = interimBaseline ?? prefix.Baseline;
                Simulator simulator = restored ?? await RestoreJournalSegmentBaselineAsync(baseline, snapshot, initializeSimulator, allowActivityTraffic: prefix.AllowActivityTraffic, cancellationToken).ConfigureAwait(false);
                CommandLog log = simulator.Log;
                if (baseline.ProfileSelections.ActivityType == ActivityType.Activity)
                    log.UseJournalOnlyReplay(); // Journal playback does not reconstruct a manual replay prefix.
                JournalWindowReader interimReader = null;
                try
                {
                    MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                    log.journalPlayback = new JournalPlaybackState(locomotive, new Queue<JournalBatch>());
                    if (locomotive.CruiseControl?.SelectedSpeedPressed == true)
                        log.replaySpeedPreset = locomotive.CruiseControl;
                    log.SetJournalDieselCapabilities(baseline, locomotive);
                    if (prefix.LeadIn != null)
                    {
                        await log.BeginJournalWindowAsync(prefix.Spool, prefix.LeadIn, prefix.RecordsSteps, exact: true, cancellationToken).ConfigureAwait(false);
                        await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, cancellationToken).ConfigureAwait(false);
                    }
                    JournalPlaybackWindow playback = interimBaseline == null ? prefix.Playback : prefix.Playback with
                    {
                        Start = new JournalPlaybackPosition { Offset = interimStart.Offset },
                        StartJournalTime = interimStart.JournalTime,
                    };
                    await log.BeginJournalWindowAsync(prefix.Spool, playback, prefix.RecordsSteps, exact, cancellationToken).ConfigureAwait(false);
                    if (interimBaseline == null)
                    {
                        log.ownedJournalSpool = prefix.Spool;
                        prefix.Spool = null;
                    }
                    else
                    {
                        interimReader = log.journalWindowReader;
                        if (exact)
                            await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, cancellationToken).ConfigureAwait(false);
                        else
                            await CommandJournalRecovery.AdvanceToCutoffAsync(simulator, cancellationToken).ConfigureAwait(false);
                    }

                    if (interimBaseline == null && (!prefix.RecordsSteps || !exact)
                        && (playback.StartJournalTime.HasValue ? playback.StartJournalTime == playback.EndJournalTime : simulator.ClockTime == playback.EndClock))
                        simulator.Update(0);

                    log.recoveryBranchSelections = JournalSegmentBaseline.DetachSelections(baseline.ProfileSelections);
                    return simulator;
                }
                catch
                {
                    Task pendingRead = (interimReader ?? (interimBaseline == null ? null : log.journalWindowReader))?.PendingRead;
                    log.ReleaseJournalPlaybackData();
                    // Another candidate will reuse the spool's stream and read buffer.
                    if (pendingRead != null)
                        await pendingRead.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    throw;
                }
            }
        }
    }
}