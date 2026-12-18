using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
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

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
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

        private sealed class ValidatedJournalPrefix : IDisposable
        {
            public JournalPlaybackSpool Spool { get; set; }
            public required JournalSegmentBaseline Baseline { get; init; }
            public required JournalPlaybackWindow Playback { get; init; }
            public JournalPlaybackWindow LeadIn { get; init; }
            public required bool RecordsSteps { get; init; }
            public required bool IncompleteTail { get; init; }
            public bool HistoryRequiresFullReplay { get; init; }
            public bool AllowActivityTraffic { get; init; }
            public required ImmutableArray<JournalFileExtent> PortableFiles { get; init; }
            public ReadOnlyMemory<byte> TerminalFrame { get; init; }
            public long JournalFrameBytes { get; init; }
            public ImmutableDictionary<long, double> InterimJournalTimes { get; init; }

            public void Dispose() => Spool?.Dispose();
        }

        private readonly record struct JournalPlaybackPosition
        {
            public long Offset { get; init; }
            public int Input { get; init; }
            public int Step { get; init; }
        }

        private sealed record JournalPlaybackWindow
        {
            public required JournalPlaybackPosition Start { get; init; }
            public required JournalPlaybackPosition End { get; init; }
            public double? StartJournalTime { get; init; }
            public double? EndJournalTime { get; init; }
            public required double EndClock { get; init; }
        }

        private sealed record JournalMarkerLocation
        {
            public required JournalSaveMarker Marker { get; init; }
            public required JournalPlaybackPosition Position { get; init; }
            public required long InputOrdinal { get; init; }
            public required long StepOrdinal { get; init; }
            public required int Segment { get; init; }
            public double? JournalTime { get; init; }
        }

        /// <summary>Stages replay through the exact marker bound to the named save, starting at the retained origin.</summary>
        public static Task<Simulator> ReplayBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
            => ReplayBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, false, initializeSimulator, cancellationToken);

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
                    prefix = await ReadBoundJournalMarkerAsync(savePath, staging.FullName, profileName, true, true, null, false, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    DeletePortableStaging(staging);
                }
            }
            else
            {
                prefix = await ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, true, false, null, false, cancellationToken).ConfigureAwait(false);
            }
            return await StageValidatedJournalAsync(prefix, true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Reconstructs the previous local save's marker and stages visible playback to the selected save.</summary>
        public static async Task<Simulator> ReplayFromPreviousBoundJournalMarkerAsync(string savePath, string userDataFolder, string recoveryRoot, string profileName,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            IEnumerable<string> previousSaveLinks = SaveFileResolver.EnumeratePreviousSaveLinks(savePath, userDataFolder);
            ValidatedJournalPrefix prefix = await ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, true, false, previousSaveLinks, false, cancellationToken).ConfigureAwait(false);
            return await StageValidatedJournalAsync(prefix, true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<ValidatedJournalPrefix> ReadBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, bool requireProfile, bool portable,
            IEnumerable<string> previousSaveLinks, bool export, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, GameSaveState snapshot) = await GameSaveFile.ReadMarkerCheckpointAsync(savePath, cancellationToken).ConfigureAwait(false);
            bool authoredActivity = snapshot.ProfileSelections?.ActivityType == ActivityType.Activity;
            if (snapshot.MultiplayerGame || snapshot.ViewerSaveState == null || snapshot.ProfileSelections == null
                || !(JournalSegmentBaseline.IsExploreMode(snapshot.ProfileSelections.ActivityType)
                    || (authoredActivity && !portable && !export && previousSaveLinks == null)))
                throw new InvalidDataException("This save mode does not support the requested checkpoint replay.");

            string sessionFolder = Path.Combine(recoveryRoot, sessionId.ToString("N"));
            using FileStream sessionLease = portable || export ? null : RecoverySessionTrash.AcquireSessionReadLease(recoveryRoot, sessionId);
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
            ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(RecoveryCatalog.DiscoverSessionPrefixPairs(sessionFolder), 0, checkpointId, sessionId, 1, null,
                savePaths, export, portable, cancellationToken).ConfigureAwait(false);

            if (snapshot.SimulatorSaveState == null || snapshot.SimulatorSaveState.ClockTime != prefix.Playback.EndClock)
            {
                prefix.Dispose();
                throw new InvalidDataException("The committed marker clock does not match the bound save.");
            }
            if (authoredActivity && (!JournalSegmentBaseline.SameAuthoredActivity(snapshot.ProfileSelections, prefix.Baseline.ProfileSelections)
                || !JournalSegmentBaseline.ValidAuthoredActivitySnapshot(snapshot.SimulatorSaveState.Activity, prefix.Baseline.Snapshot.Activity.Events.Count)))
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
        public static Task<(Simulator Simulator, bool IncompleteTail)> RecoverCommandJournalAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            StageCommandJournalAsync(retainedPairs, recoveryMarginSeconds, null, null, 1, initializeSimulator, cancellationToken);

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

            (Simulator simulator, _) = await StageCommandJournalAsync(retainedPairs, 0, checkpointId, expectedSessionId, startSegment, initializeSimulator, cancellationToken).ConfigureAwait(false);
            return simulator;
        }

        /// <summary>Stages exact replay from an explicitly trusted local handoff, without validating its predecessor history.</summary>
        public static async Task<(Simulator Simulator, long JournalFrameBytes, long SpoolBytes)> ReplayJournalFromTrustedHandoffAsync(
            ImmutableArray<(string JournalPath, string BaselinePath)> suffixPairs, Guid checkpointId, Guid? expectedSessionId,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            if (checkpointId == Guid.Empty)
                throw new ArgumentException("Exact journal replay requires a checkpoint ID.", nameof(checkpointId));

            ValidatedJournalPrefix suffix = await ReadValidatedJournalPrefixAsync(suffixPairs, 0, checkpointId, expectedSessionId, 1, null, null, false, false, true, null, cancellationToken).ConfigureAwait(false);
            long spoolBytes = suffix.Spool.Position;
            Simulator simulator = await StageValidatedJournalAsync(suffix, true, initializeSimulator, cancellationToken).ConfigureAwait(false);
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
            if (expectedSessionId.HasValue && expectedSessionId.Value != sessionId)
                throw new InvalidDataException("The starting and destination saves do not belong to the same journal session.");
            if (snapshot.MultiplayerGame || snapshot.ViewerSaveState == null || snapshot.ProfileSelections == null
                || !JournalSegmentBaseline.IsExploreMode(snapshot.ProfileSelections.ActivityType))
                throw new InvalidDataException("A pinned replay start requires a single-player Explore save.");

            ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(retainedPairs, 0, checkpointId, sessionId, 1, startMarker, null, false, false, cancellationToken).ConfigureAwait(false);
            using (prefix)
            {
                JournalSegmentBaseline baseline = prefix.Baseline;
                // This is a conservative same-version equality gate, not a canonical snapshot hash.
                if (snapshot.GameTime != baseline.GameTime || snapshot.SimulatorSaveState == null || snapshot.SimulatorSaveState.ClockTime != baseline.ClockTime
                    || !string.Equals(snapshot.Path, baseline.PathName, StringComparison.OrdinalIgnoreCase)
                    || !snapshot.InitialLocation.Equals(baseline.InitialLocation)
                    || JournalSegmentBaseline.DetachSelections(snapshot.ProfileSelections) != baseline.ProfileSelections
                    || !MemoryPackSerializer.Serialize(snapshot.SimulatorSaveState).AsSpan().SequenceEqual(MemoryPackSerializer.Serialize(baseline.Snapshot)))
                    throw new InvalidDataException("The starting save does not match the retained handoff snapshot.");

                return await StageValidatedJournalAsync(prefix, true, initializeSimulator, snapshot.SimulatorSaveState, cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<(Simulator Simulator, bool IncompleteTail)> StageCommandJournalAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds, Guid? checkpointId, 
            Guid? expectedSessionId, int startSegment, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            List<InterimReplayStart> recoveryStarts = checkpointId.HasValue ? null : [];
            using ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(retainedPairs, recoveryMarginSeconds, checkpointId, expectedSessionId,
                startSegment, null, null, false, false, false, recoveryStarts, cancellationToken).ConfigureAwait(false);
            Simulator simulator = recoveryStarts == null ? null : (await TryStageInterimAsync(prefix, recoveryStarts, false, initializeSimulator, cancellationToken).ConfigureAwait(false)).Simulator;
            simulator ??= await StageValidatedJournalAsync(prefix, checkpointId.HasValue, initializeSimulator, cancellationToken).ConfigureAwait(false);
            return (simulator, prefix.IncompleteTail);
        }

        private static Task<ValidatedJournalPrefix> ReadValidatedJournalPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds, Guid? checkpointId,
            Guid? expectedSessionId, int startSegment, Guid? startMarker, Dictionary<Guid, List<string>> previousSaves, bool encodePortableTerminal, bool requirePortableEnd, CancellationToken cancellationToken) =>
            ReadValidatedJournalPrefixAsync(retainedPairs, recoveryMarginSeconds, checkpointId, expectedSessionId, startSegment, startMarker, previousSaves,
                encodePortableTerminal, requirePortableEnd, false, null, cancellationToken);

        private static async Task<ValidatedJournalPrefix> ReadValidatedJournalPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds, Guid? checkpointId,
            Guid? expectedSessionId, int startSegment, Guid? startMarker, Dictionary<Guid, List<string>> previousSaves, bool encodePortableTerminal, bool requirePortableEnd,
            bool trustedHandoff, List<InterimReplayStart> interimStarts, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<FileStream> baselineLocks = [];
            JournalPlaybackSpool spool = encodePortableTerminal ? null : new JournalPlaybackSpool();

            try
            {
                try
                {
                    ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(retainedPairs, recoveryMarginSeconds, checkpointId, expectedSessionId,
                        startSegment, startMarker, previousSaves, encodePortableTerminal, requirePortableEnd, spool, baselineLocks, trustedHandoff, interimStarts, null, null, cancellationToken).ConfigureAwait(false);
                    if (spool != null)
                        await spool.SealAsync(cancellationToken).ConfigureAwait(false);
                    // The returned prefix owns the spool until staging either transfers or disposes it.
                    return prefix;
                }
                finally
                {
                    foreach (FileStream baselineLock in baselineLocks)
                        await baselineLock.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                spool?.Dispose();
                throw;
            }
        }

        private static async Task<ValidatedJournalPrefix> ReadValidatedJournalPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds, Guid? checkpointId,
            Guid? expectedSessionId, int startSegment, Guid? startMarker, Dictionary<Guid, List<string>> previousSaves, bool encodePortableTerminal, bool requirePortableEnd,
            JournalPlaybackSpool spool, List<FileStream> baselineLocks, bool trustedHandoff, List<InterimReplayStart> interimStarts, JournalContinueSnapshot cleanClose, IncrementalHash historyHash, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(retainedPairs);
            if (!double.IsFinite(recoveryMarginSeconds) || recoveryMarginSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(recoveryMarginSeconds));
            cancellationToken.ThrowIfCancellationRequested();

            int pairCount = retainedPairs.Count;
            if (pairCount is <= 0 or > RecoveryCatalog.MaxRetainedPairs)
                throw new ArgumentException($"Supply between 1 and {RecoveryCatalog.MaxRetainedPairs} retained journal pairs.", nameof(retainedPairs));
            if (startSegment < 1 || startSegment > pairCount)
                throw new ArgumentOutOfRangeException(nameof(startSegment), "The starting segment must exist in the retained chain.");

            bool exact = checkpointId.HasValue;
            JournalMarkerLocation destination = null;
            JournalMarkerLocation pinnedStart = null;
            JournalMarkerLocation previous = null;
            HashSet<Guid> seenPreviousMarkers = [];
            HashSet<Guid> duplicatePreviousMarkers = [];
            bool recordsSteps = false;
            List<(JournalHeader Header, string BaselinePath, long Offset, long FirstInput, long FirstStep, double EndOfTrainTime, double SignalTime, double ResetTime)> segments = new(pairCount);
            Dictionary<long, double> interimJournalTimes = null;
            ImmutableArray<JournalFileExtent>.Builder portableFiles = ImmutableArray.CreateBuilder<JournalFileExtent>();
            ReadOnlyMemory<byte> terminalFrame = default;
            HashSet<Guid> baselineIds = new HashSet<Guid>();
            int legacyBatchCount = 0;
            long inputCount = 0;
            long stepCount = 0;
            long journalFrameBytes = 0;
            long lastBatch = 0;
            long lastSequence = 0;
            double horizon = 0;
            double routeHorizon = 0;
            bool incompleteTail = false;
            bool historyRequiresFullReplay = false;
            bool allowActivityTraffic = false;
            JournalSegmentBaseline origin = null;
            double? elapsedGameTime = null;

            for (int index = 0; index < pairCount; index++)
            {
                (string journalPath, string baselinePath) = ResolveCommandJournalPair(retainedPairs[index].JournalPath, retainedPairs[index].BaselinePath);
                long firstInput = inputCount;
                long firstStep = stepCount;
                long firstOffset = spool?.Position ?? 0;
                double endOfTrainTime = double.PositiveInfinity;
                double signalTime = double.PositiveInfinity;
                double resetTime = double.PositiveInfinity;
                // The selected baseline may only be known at the tip. Retain the file, not its decoded snapshot.
                FileStream baselineLock = File.Open(baselinePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                baselineLocks.Add(baselineLock);
                bool replayOnly = RecoveryBaselineHeaderCodec.ReadReplayOnly(baselineLock);
                if (replayOnly && (!exact || pairCount != 1 || trustedHandoff || startMarker.HasValue || previousSaves != null
                    || encodePortableTerminal || requirePortableEnd || interimStarts != null || cleanClose != null))
                    throw new InvalidDataException("A replay-only Activity journal supports only local replay from the origin to a marker.");
                JournalSegmentBaseline baseline = await JournalSegmentBaseline.ReadAsync(baselinePath, cancellationToken).ConfigureAwait(false);
                if (replayOnly && baseline.ProfileSelections.ActivityType != ActivityType.Activity)
                    throw new InvalidDataException("Only authored Activity journals can be marked replay-only.");
                allowActivityTraffic |= replayOnly;
                if (origin != null && baseline.CapturesSlipperyTrackDraws != origin.CapturesSlipperyTrackDraws)
                    throw new InvalidDataException("Slippery-track capture must remain consistent across retained segments.");
                if (baseline.ProfileSelections.ActivityType == ActivityType.Activity
                    && (pairCount != 1 || trustedHandoff || startMarker.HasValue || previousSaves != null || encodePortableTerminal || requirePortableEnd || cleanClose != null))
                    throw new InvalidDataException("Authored Activity journals support only one local root segment.");
                historyRequiresFullReplay |= baseline.Snapshot.Weather != WeatherType.Clear || baseline.Snapshot.AdvancedAdhesionEnabled == true;
                // A missing draw cannot be detected from the journal bytes alone.
                if (baseline.CapturesSlipperyTrackDraws || (baseline.ProfileSelections.ActivityType == ActivityType.Explorer
                    && baseline.Snapshot.Trains?.Any(train => train.TrainCars?.Count == 1
                        && train.TrainCars[0].LocomotiveSaveState?.DieselLocomotiveSaveState != null) == true))
                    historyRequiresFullReplay = true;
                if (historyHash != null)
                    historyHash.AppendData(await SHA256.HashDataAsync(baselineLocks[^1], cancellationToken).ConfigureAwait(false));
                double? segmentGameTime = baseline.GameTime;
                List<InterimReplayStart> anchors = interimStarts == null || index != 0 || baseline.ProfileSelections.ActivityType == ActivityType.Activity
                    ? null : await ReadInterimAnchorsAsync(journalPath, index + 1, cancellationToken).ConfigureAwait(false);
                byte[] interimDigest = anchors?.Count > 0 ? await JournalInterimCheckpoint.HashBaselineAsync(baselinePath, cancellationToken).ConfigureAwait(false) : null;
                JournalBatch finalBatch = null;
                int maxFileExtents = encodePortableTerminal ? PortableReplayEntryLimit - portableFiles.Count - 1 : 0;
                if (encodePortableTerminal && maxFileExtents <= 0)
                    throw new InvalidDataException("The selected history exceeds the portable replay file-count limit.");
                JournalScanResult scan = await JournalFile.ScanUntilAsync(journalPath, async (batch, previousClock, hasSteps, frame) =>
                {
                    if (!hasSteps && (++legacyBatchCount > CommandJournalRecovery.MaxLegacyBatches || inputCount + batch.Inputs.Length > CommandJournalRecovery.MaxLegacyInputs))
                        throw new InvalidDataException("Clock-only command journals exceed the supported playback window.");

                    long offset = spool?.Position ?? 0;
                    finalBatch = batch;
                    historyHash?.AppendData(frame.Span[^SHA256.HashSizeInBytes..]);
                    if (segmentGameTime.HasValue)
                    {
                        double gameTime = segmentGameTime.Value;
                        foreach (double step in batch.Steps)
                            gameTime += step;
                        segmentGameTime = gameTime;
                    }
                    double inputJournalTime = previousClock;
                    int advancedSteps = 0;
                    bool splitTimeline = batch.SplitTimeline;
                    for (int inputIndex = 0; inputIndex < batch.Inputs.Length; inputIndex++)
                    {
                        IJournalInput input = batch.Inputs[inputIndex];
                        int step = hasSteps ? batch.InputStepPositions[inputIndex] : 0;
                        if (input is JournalSlipperyTrackDraw && (!hasSteps || !baseline.CapturesSlipperyTrackDraws))
                            throw new InvalidDataException("Slippery-track draws require a capture-capable journal segment with recorded steps.");
                        if (splitTimeline)
                        {
                            while (advancedSteps < step)
                                inputJournalTime += batch.Steps[advancedSteps++];
                        }
                        double inputTime = splitTimeline ? inputJournalTime : input.ClockTime;
                        if (input is JournalSaveMarker marker)
                        {
                            if (marker.CheckpointId == startMarker)
                            {
                                if (pinnedStart != null)
                                    throw new InvalidDataException("The selected journal does not contain a unique committed starting marker.");
                                pinnedStart = LocateMarker(marker);
                            }
                            if (marker.CheckpointId == checkpointId)
                            {
                                if (destination != null)
                                    throw new InvalidDataException("The selected journal does not contain a unique committed save marker.");
                                destination = LocateMarker(marker);
                            }
                            else if (destination == null && previousSaves != null && previousSaves.ContainsKey(marker.CheckpointId))
                            {
                                if (!seenPreviousMarkers.Add(marker.CheckpointId))
                                    duplicatePreviousMarkers.Add(marker.CheckpointId);
                                previous = LocateMarker(marker);
                            }
                        }
                        else if (destination == null)
                        {
                            switch (input)
                            {
                                case JournalWeatherLimitation:
                                case AdhesionInput:
                                case CabMultiPositionInput:
                                case ExploreWeatherInput weather when weather.Weather.Type != WeatherType.Clear:
                                    historyRequiresFullReplay = true;
                                    break;
                                case EndOfTrainControlInput or EndOfTrainMountInput:
                                    endOfTrainTime = Math.Min(endOfTrainTime, inputTime);
                                    break;
                                case ExplorerSignalInput:
                                    signalTime = Math.Min(signalTime, inputTime);
                                    break;
                                case OutOfControlResetInput:
                                    resetTime = Math.Min(resetTime, inputTime);
                                    break;
                            }
                        }

                        JournalMarkerLocation LocateMarker(JournalSaveMarker saveMarker) => new JournalMarkerLocation
                        {
                            Marker = saveMarker,
                            Position = new JournalPlaybackPosition { Offset = offset, Input = inputIndex, Step = step },
                            InputOrdinal = inputCount + inputIndex,
                            StepOrdinal = stepCount + step,
                            Segment = index,
                            JournalTime = splitTimeline ? inputTime : null,
                        };
                    }
                    if (spool != null)
                        await spool.AppendAsync(previousClock, splitTimeline ? batch.StartRouteClock : null, baseline.CapturesSlipperyTrackDraws,
                            frame, cancellationToken).ConfigureAwait(false);
                    if (interimDigest != null && hasSteps && destination == null)
                    {
                        interimDigest = JournalInterimCheckpoint.ExtendDigest(interimDigest, frame.Span[^SHA256.HashSizeInBytes..]);
                        foreach (InterimReplayStart anchor in anchors)
                        {
                            if (anchor.Batch == batch.Number && interimDigest.AsSpan().SequenceEqual(anchor.Digest.AsSpan()))
                            {
                                interimStarts.Add(anchor with { Offset = spool.Position, SegmentBaseline = baseline.BaselineId, Session = baseline.SessionId,
                                    Clock = batch.EndRouteClock, GameTime = segmentGameTime, ExternalVigilance = baseline.ExternalVigilance,
                                    Route = baseline.RouteHierarchy, PathId = baseline.ProfileSelections.PathId, SignalCheckpointRequired = baseline.SignalCheckpoint != null,
                                    CapturesSlipperyTrackDraws = baseline.CapturesSlipperyTrackDraws });
                                if (splitTimeline)
                                    (interimJournalTimes ??= [])[spool.Position] = batch.ClockTime;
                            }
                        }
                    }
                    journalFrameBytes += frame.Length;
                    inputCount += batch.Inputs.Length;
                    stepCount += batch.Steps.Length;
                    return destination == null;
                }, maxFileExtents, cancellationToken).ConfigureAwait(false);

                if ((requirePortableEnd || cleanClose != null) && JournalFile.HasLaterContinuation(journalPath, scan.LastPart))
                    throw new InvalidDataException("The selected journal contains unvalidated continuations.");

                JournalHeader header = scan.Header;
                if (expectedSessionId.HasValue && header.SessionId != expectedSessionId.Value)
                    throw new InvalidDataException("The journal session does not match the checkpoint binding.");

                if (index == 0)
                    recordsSteps = scan.RecordsSteps;
                else if (recordsSteps != scan.RecordsSteps)
                    throw new InvalidDataException("Retained command journals disagree on whether native steps were recorded.");
                else if (header.JournalTime.HasValue != segments[0].Header.JournalTime.HasValue)
                    throw new InvalidDataException("Retained command journals disagree on whether the route clock and journal timeline are separate.");
                
                JournalPredecessor predecessor = header.Predecessor;
                
                if (index == 0 && trustedHandoff)
                {
                    if (!recordsSteps || predecessor == null || predecessor.BaselineId == header.BaselineId || !baseline.GameTime.HasValue)
                        throw new InvalidDataException("Fast replay requires a retained handoff with recorded native steps and a game clock.");
                    baselineIds.Add(predecessor.BaselineId);
                }
                else if (index == 0 ? predecessor != null : predecessor == null || header.SessionId != segments[0].Header.SessionId
                    || predecessor.BaselineId != segments[index - 1].Header.BaselineId || predecessor.BatchNumber != lastBatch
                    || predecessor.InputSequence != lastSequence || header.ClockTime != routeHorizon || (header.JournalTime ?? header.ClockTime) != horizon)
                    throw new InvalidDataException("Retained command journals do not form a contiguous root-to-tip chain.");
                
                if (!baselineIds.Add(header.BaselineId) || (scan.IncompleteTail && index < pairCount - 1))
                    throw new InvalidDataException("A retained journal is duplicated or has an incomplete tail before a successor.");

                if (header.SessionId != baseline.SessionId || header.BaselineId != baseline.BaselineId || header.ClockTime != baseline.ClockTime)
                    throw new InvalidDataException("A retained journal header does not match its startup baseline.");
                if (baseline.CapturesSlipperyTrackDraws && !recordsSteps)
                    throw new InvalidDataException("Slippery-track capture requires recorded native steps.");
                if (recordsSteps && (!baseline.ExternalVigilance.HasValue || (origin != null && baseline.ExternalVigilance != origin.ExternalVigilance)))
                    throw new InvalidDataException("A retained journal does not have consistent external-vigilance settings.");
                if (recordsSteps && index != 0 && baseline.GameTime != elapsedGameTime)
                    throw new InvalidDataException("A retained journal baseline does not match the elapsed game clock of its predecessor.");
                elapsedGameTime = segmentGameTime;
                if (origin != null && (!string.Equals(baseline.RouteHierarchy, origin.RouteHierarchy, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(baseline.ProfileSelections.PathId, origin.ProfileSelections.PathId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Retained command journal baselines do not use the same Explore route and path.");
                origin ??= baseline;

                segments.Add((header, baselinePath, firstOffset, firstInput, firstStep, endOfTrainTime, signalTime, resetTime));
                if (encodePortableTerminal)
                {
                    portableFiles.Add(new JournalFileExtent { Path = baselinePath, Length = new FileInfo(baselinePath).Length });
                    portableFiles.AddRange(scan.Files);
                }
                lastBatch = finalBatch?.Number ?? 0;
                lastSequence = finalBatch == null ? 0 : finalBatch.FirstSequence + finalBatch.Inputs.Length - 1;
                horizon = finalBatch?.ClockTime ?? header.JournalTime ?? header.ClockTime;
                routeHorizon = finalBatch?.EndRouteClock ?? header.ClockTime;
                incompleteTail = scan.IncompleteTail;
                
                if (destination != null)
                {
                    if (requirePortableEnd && (index != pairCount - 1 || scan.ValidLength != new FileInfo(scan.LastPartPath).Length
                        || destination.InputOrdinal != inputCount - 1
                        || destination.StepOrdinal != stepCount || destination.Marker.ClockTime != routeHorizon
                        || (destination.JournalTime ?? destination.Marker.ClockTime) != horizon))
                        throw new InvalidDataException("A portable replay must end at its bound save marker.");
                    if (encodePortableTerminal)
                    {
                        terminalFrame = JournalFile.EncodeMarkerBatch(finalBatch, destination.Position.Input, scan.LastBatchStartClock,
                            header.JournalTime.HasValue ? scan.LastBatchStartRouteClock : null, recordsSteps);
                        portableFiles[^1] = portableFiles[^1] with { Length = scan.LastBatchOffset };
                    }
                    break;
                }
            }

            if (cleanClose != null)
            {
                JournalSegmentBaseline final = cleanClose.Baseline;
                if (incompleteTail || !recordsSteps || final.BaselineId != segments[^1].Header.BaselineId || cleanClose.SegmentCount != segments.Count || cleanClose.BatchNumber != lastBatch || cleanClose.InputSequence != lastSequence
                    || final.ClockTime != routeHorizon || !elapsedGameTime.HasValue || final.GameTime != elapsedGameTime || final.ExternalVigilance != origin.ExternalVigilance || final.ProfileSelections != origin.ProfileSelections
                    || !string.Equals(final.RouteHierarchy, origin.RouteHierarchy, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The Continue snapshot does not match the terminal journal boundary.");
            }

            JournalHeader originHeader = segments[0].Header;
            double cutoff = Math.Max(originHeader.JournalTime ?? originHeader.ClockTime, horizon - recoveryMarginSeconds);
            if (exact)
            {
                if (destination == null)
                    throw new InvalidDataException("The selected journal does not contain a unique committed save marker.");

                cutoff = destination.JournalTime ?? destination.Marker.ClockTime;

                if (startMarker.HasValue)
                {
                    int successor = pinnedStart == null ? segments.Count : pinnedStart.Segment + 1;
                    if (!recordsSteps || pinnedStart == null || pinnedStart.InputOrdinal >= destination.InputOrdinal || successor >= segments.Count
                        || segments[successor].FirstInput != pinnedStart.InputOrdinal + 1 || segments[successor].FirstStep != pinnedStart.StepOrdinal
                        || segments[successor].Header.ClockTime != pinnedStart.Marker.ClockTime || segments[successor].Header.JournalTime != pinnedStart.JournalTime)
                        throw new InvalidDataException("The starting marker is not at an exact recorded handoff before the destination marker.");
                    startSegment = successor + 1;
                }
                
                if (startSegment > 1 && (!recordsSteps || startSegment > segments.Count || segments[startSegment - 1].FirstInput > destination.InputOrdinal || segments[startSegment - 1].FirstStep > destination.StepOrdinal))
                    throw new InvalidDataException("The selected segment is not a recorded checkpoint before the marker.");
            }
            // A successor snapshot can contain predecessor inputs at its own clock. At equality replay from before it.
            int selectedIndex = exact ? startSegment - 1 : Math.Max(0, segments.FindLastIndex(segment => (segment.Header.JournalTime ?? segment.Header.ClockTime) < cutoff));
            // The interim restorer's legacy route check may decline more split anchors; never offer one at or beyond the journal cutoff.
            if (!exact && interimJournalTimes != null)
                interimStarts.RemoveAll(anchor => interimJournalTimes[anchor.Offset] >= cutoff);
            JournalSegmentBaseline selected = selectedIndex == 0 ? origin : await JournalSegmentBaseline.ReadAsync(segments[selectedIndex].BaselinePath, cancellationToken).ConfigureAwait(false);
            if (selected.SessionId != segments[selectedIndex].Header.SessionId || selected.BaselineId != segments[selectedIndex].Header.BaselineId
                || selected.ClockTime != segments[selectedIndex].Header.ClockTime)
                throw new InvalidDataException("The selected startup baseline changed during journal validation.");
            for (int index = selectedIndex; index < segments.Count; index++)
            {
                double limit = exact ? double.PositiveInfinity : cutoff;
                if (segments[index].EndOfTrainTime < limit && (!recordsSteps || !selected.GameTime.HasValue))
                    throw new InvalidDataException("End-of-train journal inputs require a retained game clock and recorded native steps.");
                if (segments[index].SignalTime < limit && (!recordsSteps || selected.SignalCheckpoint == null))
                    throw new InvalidDataException("Explore signal journal inputs require a compatible signal checkpoint and recorded native steps.");
                if (segments[index].ResetTime < limit && (!recordsSteps || selected.SignalCheckpoint == null))
                    throw new InvalidDataException("Journal out-of-control resets require a compatible signal checkpoint and recorded native steps.");
            }

            JournalPlaybackPosition playbackStart = new JournalPlaybackPosition { Offset = segments[selectedIndex].Offset };
            double? startJournalTime = segments[selectedIndex].Header.JournalTime;
            JournalPlaybackWindow leadIn = null;
            if (previousSaves != null)
            {
                if (!recordsSteps)
                    throw new InvalidDataException("Save-to-save journal replay requires recorded native steps.");
                if (previous == null)
                    throw new InvalidDataException("No earlier linked save is present in the committed journal history.");
                if (duplicatePreviousMarkers.Contains(previous.Marker.CheckpointId))
                    throw new InvalidDataException("The selected journal does not contain a unique committed starting marker.");
                await ValidatePreviousSaveAsync(previous.Marker, previousSaves[previous.Marker.CheckpointId]).ConfigureAwait(false);
                leadIn = new JournalPlaybackWindow
                {
                    Start = playbackStart,
                    End = previous.Position,
                    StartJournalTime = startJournalTime,
                    EndJournalTime = previous.JournalTime,
                    EndClock = previous.Marker.ClockTime,
                };
                playbackStart = previous.Position with { Input = previous.Position.Input + 1 };
                startJournalTime = previous.JournalTime;
            }

            return new ValidatedJournalPrefix
            {
                Baseline = selected,
                Spool = spool,
                Playback = new JournalPlaybackWindow
                {
                    Start = playbackStart,
                    End = destination?.Position ?? new JournalPlaybackPosition { Offset = spool?.Position ?? 0 },
                    StartJournalTime = startJournalTime,
                    EndJournalTime = originHeader.JournalTime.HasValue ? cutoff : null,
                    // At a split recovery cutoff only the scheduling time is known until playback runs.
                    EndClock = destination?.Marker.ClockTime ?? cutoff,
                },
                LeadIn = leadIn,
                RecordsSteps = recordsSteps,
                IncompleteTail = incompleteTail,
                HistoryRequiresFullReplay = historyRequiresFullReplay,
                AllowActivityTraffic = allowActivityTraffic,
                PortableFiles = portableFiles.ToImmutable(),
                TerminalFrame = terminalFrame,
                JournalFrameBytes = journalFrameBytes,
                InterimJournalTimes = interimJournalTimes?.ToImmutableDictionary(),
            };

            async Task ValidatePreviousSaveAsync(JournalSaveMarker marker, List<string> paths)
            {
                foreach (string path in paths.Order(StringComparer.Ordinal))
                {
                    try
                    {
                        (Guid sessionId, Guid markerId, GameSaveState snapshot) = await GameSaveFile.ReadMarkerCheckpointAsync(path, cancellationToken).ConfigureAwait(false);
                        if (sessionId == expectedSessionId && markerId == marker.CheckpointId && !snapshot.MultiplayerGame && snapshot.ViewerSaveState != null
                            && snapshot.ProfileSelections != null && JournalSegmentBaseline.IsExploreMode(snapshot.ProfileSelections.ActivityType)
                            && snapshot.SimulatorSaveState?.ClockTime == marker.ClockTime)
                            return;
                        Trace.TraceWarning($"Previous save '{path}' does not match its committed Explore marker.");
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not validate previous save '{path}': {error.Message}");
                    }
                }
                throw new InvalidDataException("The previous save does not match its committed Explore marker.");
            }

        }

        private static Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            StageValidatedJournalAsync(prefix, exact, initializeSimulator, prefix.Baseline.Snapshot, cancellationToken);

        private static async Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator,
            SimulatorSaveState snapshot, CancellationToken cancellationToken) =>
            await StageValidatedJournalAsync(prefix, exact, initializeSimulator, snapshot, null, 0, null, cancellationToken).ConfigureAwait(false);

        private static async Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator,
            SimulatorSaveState snapshot, JournalSegmentBaseline interimBaseline, long interimOffset, Simulator restored, CancellationToken cancellationToken)
        {
            using (interimBaseline == null ? prefix : null)
            {
                JournalSegmentBaseline baseline = interimBaseline ?? prefix.Baseline;
                Simulator simulator = restored ?? await RestoreJournalSegmentBaselineAsync(baseline, snapshot, initializeSimulator, prefix.AllowActivityTraffic, cancellationToken).ConfigureAwait(false);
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
                        await log.BeginJournalWindowAsync(prefix.Spool, prefix.LeadIn, prefix.RecordsSteps, true, cancellationToken).ConfigureAwait(false);
                        await CommandJournalRecovery.AdvanceToMarkerAsync(simulator, cancellationToken).ConfigureAwait(false);
                    }
                    JournalPlaybackWindow playback = interimBaseline == null ? prefix.Playback : prefix.Playback with
                    {
                        Start = new JournalPlaybackPosition { Offset = interimOffset },
                        StartJournalTime = prefix.InterimJournalTimes?[interimOffset],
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