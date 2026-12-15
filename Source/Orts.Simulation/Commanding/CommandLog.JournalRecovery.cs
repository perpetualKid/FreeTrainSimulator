using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

        private sealed class ValidatedJournalPrefix
        {
            public required JournalSegmentBaseline Baseline { get; init; }
            public required JournalPlaybackWindow Playback { get; init; }
            public JournalPlaybackWindow LeadIn { get; init; }
            public required bool RecordsSteps { get; init; }
            public required bool IncompleteTail { get; init; }
            public required ImmutableArray<long> JournalLengths { get; init; }
            public ReadOnlyMemory<byte> TerminalFrame { get; init; }
        }

        private sealed record JournalPlaybackWindow
        {
            public required ReplayEntryBuffer Entries { get; init; }
            public required ImmutableArray<int> Positions { get; init; }
            public required ImmutableArray<double> Steps { get; init; }
            public required double EndClock { get; init; }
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
                    prefix = await ReadBoundJournalMarkerAsync(savePath, staging.FullName, profileName, true, true, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    DeletePortableStaging(staging);
                }
            }
            else
            {
                prefix = await ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, true, false, cancellationToken).ConfigureAwait(false);
            }
            return await StageValidatedJournalAsync(prefix, true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        private static Task<ValidatedJournalPrefix> ReadBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, bool requireProfile, bool portable, CancellationToken cancellationToken)
            => ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, requireProfile, portable, false, cancellationToken);

        /// <summary>Reconstructs the previous local save's marker and stages visible playback to the selected save.</summary>
        public static async Task<Simulator> ReplayFromPreviousBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName,
            Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            ValidatedJournalPrefix prefix = await ReadBoundJournalMarkerAsync(savePath, recoveryRoot, profileName, true, false, true, cancellationToken).ConfigureAwait(false);
            return await StageValidatedJournalAsync(prefix, true, initializeSimulator, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<ValidatedJournalPrefix> ReadBoundJournalMarkerAsync(string savePath, string recoveryRoot, string profileName, bool requireProfile, bool portable,
            bool fromPreviousSave, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, GameSaveState snapshot) = await GameSaveFile.ReadMarkerCheckpointAsync(savePath, cancellationToken).ConfigureAwait(false);
            if (snapshot.MultiplayerGame || snapshot.ViewerSaveState == null || snapshot.ProfileSelections?.ActivityType != ActivityType.Explorer)
                throw new InvalidDataException("A checkpoint replay requires a single-player Explore save.");

            string sessionFolder = Path.Combine(recoveryRoot, sessionId.ToString("N"));
            RecoverySummary summary = await RecoveryCatalog.ReadOriginSummaryAsync(sessionFolder, cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(summary?.ProfileName) || (requireProfile && !string.Equals(summary.ProfileName, profileName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Checkpoint replay requires the original recording profile.");
            
            Dictionary<Guid, List<string>> savePaths = null;
            if (fromPreviousSave)
            {
                savePaths = new Dictionary<Guid, List<string>>();
                foreach (string linkPath in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(savePath)), "*" + FileNameExtensions.TimelineFile))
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
                savePaths, !fromPreviousSave, portable, cancellationToken).ConfigureAwait(false);

            return snapshot.SimulatorSaveState == null || snapshot.SimulatorSaveState.ClockTime != prefix.Playback.EndClock
                ? throw new InvalidDataException("The committed marker clock does not match the bound save.")
                : prefix;
        }

        /// <summary>Stages an explicitly ordered root-to-tip Explore journal chain for replay to an exclusive recovery cutoff.</summary>
        /// <remarks>
        /// Supply inactive, unchanged files and an initializer for a fresh, unstarted simulator. Advance the returned simulator
        /// with normal updates until the log reports <see cref="ReplayPlaybackState.Cutoff"/>. The recovery margin is in simulation seconds.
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
            if (snapshot.MultiplayerGame || snapshot.ViewerSaveState == null || snapshot.ProfileSelections?.ActivityType != ActivityType.Explorer)
                throw new InvalidDataException("A pinned replay start requires a single-player Explore save.");

            ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(retainedPairs, 0, checkpointId, sessionId, 1, startMarker, null, false, false, cancellationToken).ConfigureAwait(false);
            JournalSegmentBaseline baseline = prefix.Baseline;
            // This is a conservative same-version equality gate, not a canonical snapshot hash.
            if (snapshot.GameTime != baseline.GameTime || snapshot.SimulatorSaveState.ClockTime != baseline.ClockTime
                || !string.Equals(snapshot.Path, baseline.PathName, StringComparison.OrdinalIgnoreCase)
                || !snapshot.InitialLocation.Equals(baseline.InitialLocation)
                || JournalSegmentBaseline.DetachSelections(snapshot.ProfileSelections) != baseline.ProfileSelections
                || !MemoryPackSerializer.Serialize(snapshot.SimulatorSaveState).AsSpan().SequenceEqual(MemoryPackSerializer.Serialize(baseline.Snapshot)))
                throw new InvalidDataException("The starting save does not match the retained handoff snapshot.");

            return await StageValidatedJournalAsync(prefix, true, initializeSimulator, snapshot.SimulatorSaveState, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<(Simulator Simulator, bool IncompleteTail)> StageCommandJournalAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            double recoveryMarginSeconds, Guid? checkpointId, Guid? expectedSessionId, int startSegment, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(initializeSimulator);
            ValidatedJournalPrefix prefix = await ReadValidatedJournalPrefixAsync(retainedPairs, recoveryMarginSeconds, checkpointId, expectedSessionId, startSegment, null, null, false, false, cancellationToken).ConfigureAwait(false);
            Simulator simulator = await StageValidatedJournalAsync(prefix, checkpointId.HasValue, initializeSimulator, cancellationToken).ConfigureAwait(false);
            return (simulator, prefix.IncompleteTail);
        }

        private static async Task<ValidatedJournalPrefix> ReadValidatedJournalPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, double recoveryMarginSeconds, Guid? checkpointId, 
            Guid? expectedSessionId, int startSegment, Guid? startMarker, Dictionary<Guid, List<string>> previousSaves, bool encodePortableTerminal, bool requirePortableEnd, CancellationToken cancellationToken)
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
            int markerIndex = -1;
            int startMarkerIndex = -1;
            int startMarkerSegment = -1;
            List<IJournalInput> inputs = new List<IJournalInput>();
            List<double> steps = [];
            List<int> positions = [];
            bool recordsSteps = false;
            List<(JournalHeader Header, string BaselinePath, int FirstInput, int FirstStep)> segments = new(pairCount);
            List<long> journalLengths = new(pairCount);
            ReadOnlyMemory<byte> terminalFrame = default;
            HashSet<Guid> baselineIds = new HashSet<Guid>();
            int batchCount = 0;
            long lastBatch = 0;
            long lastSequence = 0;
            double horizon = 0;
            bool incompleteTail = false;

            for (int index = 0; index < pairCount; index++)
            {
                (string journalPath, string baselinePath) = ResolveCommandJournalPair(retainedPairs[index].JournalPath, retainedPairs[index].BaselinePath);
                int firstInput = inputs.Count;
                int firstStep = steps.Count;
                JournalBatch finalBatch = null;
                JournalScanResult scan = await JournalFile.ScanUntilAsync(journalPath, batch =>
                {
                    if (++batchCount > CommandJournalRecovery.MaxRetainedBatches || inputs.Count + batch.Inputs.Length > CommandJournalRecovery.MaxRetainedInputs
                        || steps.Count + batch.Steps.Length > CommandJournalRecovery.MaxRetainedSteps)
                        throw new InvalidDataException("Retained command journals exceed the supported playback window.");

                    foreach (int position in batch.InputStepPositions)
                        positions.Add(steps.Count + position);
                    steps.AddRange(batch.Steps);
                    int batchStart = inputs.Count;
                    inputs.AddRange(batch.Inputs);
                    finalBatch = batch;

                    if (startMarker.HasValue)
                    {
                        int found = inputs.FindIndex(batchStart, input => input is JournalSaveMarker marker && marker.CheckpointId == startMarker.Value);
                        if (found >= 0)
                        {
                            if (startMarkerIndex >= 0 || inputs.FindIndex(found + 1, input => input is JournalSaveMarker marker && marker.CheckpointId == startMarker.Value) >= 0)
                                throw new InvalidDataException("The selected journal does not contain a unique committed starting marker.");
                            startMarkerIndex = found;
                            startMarkerSegment = index;
                        }
                    }
                    
                    if (exact)
                    {
                        markerIndex = inputs.FindIndex(batchStart, input => input is JournalSaveMarker marker && marker.CheckpointId == checkpointId);
                        if (markerIndex >= 0 && inputs.FindIndex(markerIndex + 1, input => input is JournalSaveMarker marker && marker.CheckpointId == checkpointId) >= 0)
                            throw new InvalidDataException("The selected journal does not contain a unique committed save marker.");
                    }
                    
                    return markerIndex < 0;
                }, cancellationToken).ConfigureAwait(false);

                JournalHeader header = scan.Header;
                if (expectedSessionId.HasValue && header.SessionId != expectedSessionId.Value)
                    throw new InvalidDataException("The journal session does not match the checkpoint binding.");

                if (index == 0)
                    recordsSteps = scan.RecordsSteps;
                else if (recordsSteps != scan.RecordsSteps)
                    throw new InvalidDataException("Retained command journals disagree on whether native steps were recorded.");
                
                JournalPredecessor predecessor = header.Predecessor;
                
                if (index == 0 ? predecessor != null : predecessor == null || header.SessionId != segments[0].Header.SessionId
                    || predecessor.BaselineId != segments[index - 1].Header.BaselineId || predecessor.BatchNumber != lastBatch
                    || predecessor.InputSequence != lastSequence || header.ClockTime != horizon)
                    throw new InvalidDataException("Retained command journals do not form a contiguous root-to-tip chain.");
                
                if (!baselineIds.Add(header.BaselineId) || (scan.IncompleteTail && index < pairCount - 1))
                    throw new InvalidDataException("A retained journal is duplicated or has an incomplete tail before a successor.");

                segments.Add((header, baselinePath, firstInput, firstStep));
                journalLengths.Add(scan.ValidLength);
                lastBatch = finalBatch?.Number ?? 0;
                lastSequence = finalBatch == null ? 0 : finalBatch.FirstSequence + finalBatch.Inputs.Length - 1;
                horizon = finalBatch?.ClockTime ?? header.ClockTime;
                incompleteTail = scan.IncompleteTail;
                
                if (markerIndex >= 0)
                {
                    if (requirePortableEnd && (index != pairCount - 1 || scan.ValidLength != new FileInfo(journalPath).Length || markerIndex != inputs.Count - 1 || positions[markerIndex] != steps.Count || inputs[markerIndex].ClockTime != horizon))
                        throw new InvalidDataException("A portable replay must end at its bound save marker.");
                    if (encodePortableTerminal)
                    {
                        terminalFrame = JournalFile.EncodeMarkerBatch(finalBatch, markerIndex - (inputs.Count - finalBatch.Inputs.Length), scan.LastBatchStartClock, recordsSteps);
                        journalLengths[^1] = scan.LastBatchOffset;
                    }
                    break;
                }
            }

            double cutoff = Math.Max(segments[0].Header.ClockTime, horizon - recoveryMarginSeconds);
            int endInput = inputs.Count;
            if (exact)
            {
                endInput = markerIndex;
                
                if (endInput < 0)
                    throw new InvalidDataException("The selected journal does not contain a unique committed save marker.");
                
                cutoff = inputs[endInput].ClockTime;

                if (startMarker.HasValue)
                {
                    int successor = startMarkerSegment + 1;
                    if (!recordsSteps || startMarkerIndex < 0 || startMarkerIndex >= endInput || successor >= segments.Count
                        || segments[successor].FirstInput != startMarkerIndex + 1 || segments[successor].FirstStep != positions[startMarkerIndex]
                        || segments[successor].Header.ClockTime != inputs[startMarkerIndex].ClockTime)
                        throw new InvalidDataException("The starting marker is not at an exact recorded handoff before the destination marker.");
                    startSegment = successor + 1;
                }
                
                if (startSegment > 1 && (!recordsSteps || startSegment > segments.Count || segments[startSegment - 1].FirstInput > endInput || segments[startSegment - 1].FirstStep > positions[endInput]))
                    throw new InvalidDataException("The selected segment is not a recorded checkpoint before the marker.");
            }
            JournalSegmentBaseline selected = null;
            int firstSelectedInput = 0;
            int firstSelectedStep = 0;
            double? elapsedGameTime = null;

            for (int index = 0; index < segments.Count; index++)
            {
                (JournalHeader header, string baselinePath, int firstInput, int firstStep) = segments[index];
                JournalSegmentBaseline baseline = await JournalSegmentBaseline.ReadAsync(baselinePath, cancellationToken).ConfigureAwait(false);
                
                if (header.SessionId != baseline.SessionId || header.BaselineId != baseline.BaselineId || header.ClockTime != baseline.ClockTime)
                    throw new InvalidDataException("A retained journal header does not match its startup baseline.");
                
                if (recordsSteps && (!baseline.ExternalVigilance.HasValue || (selected != null && baseline.ExternalVigilance != selected.ExternalVigilance)))
                    throw new InvalidDataException("A retained journal does not have consistent external-vigilance settings.");
                
                if (recordsSteps)
                {
                    if (index == 0)
                        elapsedGameTime = baseline.GameTime;
                    else if (baseline.GameTime != elapsedGameTime)
                        throw new InvalidDataException("A retained journal baseline does not match the elapsed game clock of its predecessor.");

                    int nextSegmentStep = index + 1 < segments.Count ? segments[index + 1].FirstStep : firstStep;
                    for (int step = firstStep; elapsedGameTime.HasValue && step < nextSegmentStep; step++)
                        elapsedGameTime += steps[step];
                }
                
                if (selected != null && (!string.Equals(baseline.RouteHierarchy, selected.RouteHierarchy, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(baseline.ProfileSelections.PathId, selected.ProfileSelections.PathId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Retained command journal baselines do not use the same Explore route and path.");

                // A successor snapshot can contain predecessor inputs at its own clock. At equality replay from before it.
                if (index == 0 || (exact ? index == startSegment - 1 : baseline.ClockTime < cutoff))
                {
                    selected = baseline;
                    firstSelectedInput = firstInput;
                    firstSelectedStep = firstStep;
                }
            }

            JournalPlaybackWindow leadIn = null;
            if (previousSaves != null)
            {
                if (!recordsSteps)
                    throw new InvalidDataException("Save-to-save journal replay requires recorded native steps.");
                for (int index = endInput - 1; index >= firstSelectedInput; index--)
                {
                    if (inputs[index] is not JournalSaveMarker marker || !previousSaves.TryGetValue(marker.CheckpointId, out List<string> previousPaths))
                        continue;
                    if (inputs.FindIndex(firstSelectedInput, index - firstSelectedInput,
                        input => input is JournalSaveMarker earlier && earlier.CheckpointId == marker.CheckpointId) >= 0)
                        throw new InvalidDataException("The selected journal does not contain a unique committed starting marker.");
                    await ValidatePreviousSaveAsync(marker, previousPaths).ConfigureAwait(false);
                    leadIn = BuildPlaybackWindow(firstSelectedInput, index, firstSelectedStep, positions[index], marker.ClockTime);
                    firstSelectedInput = index + 1;
                    firstSelectedStep = positions[index];
                    break;
                }
                if (leadIn == null)
                    throw new InvalidDataException("No earlier linked save is present in the committed journal history.");
            }

            return new ValidatedJournalPrefix
            {
                Baseline = selected,
                Playback = BuildPlaybackWindow(firstSelectedInput, endInput, firstSelectedStep, exact && recordsSteps ? positions[endInput] : steps.Count, cutoff),
                LeadIn = leadIn,
                RecordsSteps = recordsSteps,
                IncompleteTail = incompleteTail,
                JournalLengths = journalLengths.ToImmutableArray(),
                TerminalFrame = terminalFrame,
            };

            async Task ValidatePreviousSaveAsync(JournalSaveMarker marker, List<string> paths)
            {
                foreach (string path in paths.Order(StringComparer.Ordinal))
                {
                    try
                    {
                        (Guid sessionId, Guid markerId, GameSaveState snapshot) = await GameSaveFile.ReadMarkerCheckpointAsync(path, cancellationToken).ConfigureAwait(false);
                        if (sessionId == expectedSessionId && markerId == marker.CheckpointId && !snapshot.MultiplayerGame && snapshot.ViewerSaveState != null
                            && snapshot.ProfileSelections?.ActivityType == ActivityType.Explorer && snapshot.SimulatorSaveState?.ClockTime == marker.ClockTime)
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

            JournalPlaybackWindow BuildPlaybackWindow(int firstInput, int lastInput, int firstStep, int lastStep, double endClock)
            {
                ReplayEntryBuffer entries = new ReplayEntryBuffer();
                List<int> playbackPositions = [];
                for (int index = firstInput; index < lastInput && (exact || inputs[index].ClockTime < endClock); index++)
                {
                    if (inputs[index] is JournalSaveMarker)
                        continue;
                    if (inputs[index] is EndOfTrainControlInput or EndOfTrainMountInput && (!recordsSteps || !selected.GameTime.HasValue))
                        throw new InvalidDataException("End-of-train journal inputs require a retained game clock and recorded native steps.");
                    if (inputs[index] is ExplorerSignalInput && (!recordsSteps || selected.SignalCheckpoint == null))
                        throw new InvalidDataException("Explore signal journal inputs require a compatible signal checkpoint and recorded native steps.");
                    if (inputs[index] is OutOfControlResetInput && (!recordsSteps || selected.SignalCheckpoint == null))
                        throw new InvalidDataException("Journal out-of-control resets require a compatible signal checkpoint and recorded native steps.");
                    entries.Add(inputs[index]);
                    if (recordsSteps)
                        playbackPositions.Add(positions[index] - firstStep);
                }

                entries.Add(new JournalPlaybackBoundary(endClock));
                if (recordsSteps)
                    playbackPositions.Add(lastStep - firstStep);
                return new JournalPlaybackWindow
                {
                    Entries = entries,
                    Positions = playbackPositions.ToImmutableArray(),
                    Steps = recordsSteps ? ImmutableArray.Create<double>(CollectionsMarshal.AsSpan(steps)[firstStep..lastStep]) : [],
                    EndClock = endClock,
                };
            }
        }

        private static Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator, CancellationToken cancellationToken) =>
            StageValidatedJournalAsync(prefix, exact, initializeSimulator, prefix.Baseline.Snapshot, cancellationToken);

        private static async Task<Simulator> StageValidatedJournalAsync(ValidatedJournalPrefix prefix, bool exact, Func<ProfileSelectionsModel, CancellationToken, Task<Simulator>> initializeSimulator,
            SimulatorSaveState snapshot, CancellationToken cancellationToken)
        {
            Simulator simulator = await RestoreJournalSegmentBaselineAsync(prefix.Baseline, snapshot, initializeSimulator, cancellationToken).ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            simulator.Log.journalPlayback = new JournalPlaybackState(locomotive, new Queue<JournalBatch>());
            simulator.Log.SetJournalDieselCapabilities(prefix.Baseline, locomotive);
            if (prefix.LeadIn != null)
            {
                BeginWindow(prefix.LeadIn);
                CommandJournalRecovery.AdvanceToMarker(simulator, cancellationToken);
            }
            BeginWindow(prefix.Playback);
            
            if (simulator.ClockTime == prefix.Playback.EndClock && (!prefix.RecordsSteps || !exact))
                simulator.Update(0);
            
            simulator.Log.recoveryBranchSelections = JournalSegmentBaseline.DetachSelections(prefix.Baseline.ProfileSelections);
            return simulator;

            void BeginWindow(JournalPlaybackWindow window)
            {
                simulator.Log.BeginReplay(window.Entries, !exact, 0);
                if (prefix.RecordsSteps)
                    simulator.Log.recordedJournalPlayback = new RecordedJournalPlayback(window.Steps, window.Positions, simulator.ClockTime);
            }
        }
    }
}