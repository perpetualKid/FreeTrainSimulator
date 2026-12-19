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

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    internal static class JournalPrefixScanner
    {
        internal const int PortableReplayEntryLimit = 1056;

        private sealed record JournalMarkerLocation
        {
            public required JournalSaveMarker Marker { get; init; }
            public required JournalPlaybackPosition Position { get; init; }
            public required long InputOrdinal { get; init; }
            public required long StepOrdinal { get; init; }
            public required int Segment { get; init; }
            public double? JournalTime { get; init; }
        }

        internal static async Task<ValidatedJournalPrefix> ReadValidatedJournalPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, double recoveryMarginSeconds, Guid? checkpointId,
            Guid? expectedSessionId, int startSegment, Guid? startMarker, Dictionary<Guid, List<string>> previousSaves, bool encodePortableTerminal, bool requirePortableEnd,
            bool trustedHandoff, List<InterimReplayStart> interimStarts, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<FileStream> baselineLocks = [];
            JournalPlaybackSpool spool;

            using (spool = encodePortableTerminal ? null : new JournalPlaybackSpool())
            {
                try
                {
                    try
                    {
                        ValidatedJournalPrefix prefix = await ScanPrefixAsync(retainedPairs, resolvePair, recoveryMarginSeconds, checkpointId, expectedSessionId,
                            startSegment, startMarker, previousSaves, encodePortableTerminal, requirePortableEnd, spool, baselineLocks, trustedHandoff, interimStarts,
                            cleanClose: null, historyHash: null, cancellationToken).ConfigureAwait(false);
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
        }

        private static async Task<ValidatedJournalPrefix> ScanPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, double recoveryMarginSeconds, Guid? checkpointId,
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
                (string journalPath, string baselinePath) = resolvePair(retainedPairs[index].JournalPath, retainedPairs[index].BaselinePath);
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
                                interimStarts.Add(anchor with
                                {
                                    Offset = spool.Position,
                                    SegmentBaseline = baseline.BaselineId,
                                    Session = baseline.SessionId,
                                    Clock = batch.EndRouteClock,
                                    GameTime = segmentGameTime,
                                    ExternalVigilance = baseline.ExternalVigilance,
                                    Route = baseline.RouteHierarchy,
                                    PathId = baseline.ProfileSelections.PathId,
                                    SignalCheckpointRequired = baseline.SignalCheckpoint != null,
                                    CapturesSlipperyTrackDraws = baseline.CapturesSlipperyTrackDraws
                                });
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

        internal static async Task<byte[]> HashValidatedContinueHistoryAsync(string folder, Guid sessionId, JournalContinueSnapshot close,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, CancellationToken cancellationToken)
        {
            List<FileStream> baselineLocks = [];
            using (IncrementalHash historyHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                try
                {
                    using (await ScanPrefixAsync(RecoveryCatalog.DiscoverSessionPairs(folder), resolvePair, recoveryMarginSeconds: 0,
                        checkpointId: null, expectedSessionId: sessionId, startSegment: 1, startMarker: null, previousSaves: null,
                        encodePortableTerminal: false, requirePortableEnd: false, spool: null, baselineLocks, trustedHandoff: false,
                        interimStarts: null, cleanClose: close, historyHash, cancellationToken).ConfigureAwait(false))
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

        private static async Task<List<InterimReplayStart>> ReadInterimAnchorsAsync(string journalPath, int segment, CancellationToken token)
        {
            List<InterimReplayStart> anchors = [];
            for (int slot = 0; slot < JournalInterimCheckpoint.SlotCount; slot++)
            {
                string path = JournalInterimCheckpoint.SlotPath(journalPath, slot);
                try
                {
                    (long batch, ImmutableArray<byte> digest) = await JournalInterimCheckpoint.ReadHeaderAsync(path, token).ConfigureAwait(false);
                    anchors.Add(new InterimReplayStart { FilePath = path, Segment = segment, Batch = batch, Digest = digest });
                }
                catch (FileNotFoundException)
                {
                    // Checkpoint slots are optional.
                }
                catch (Exception error) when (IsInterimCheckpointError(error))
                {
                    Trace.TraceWarning($"Skipping interim checkpoint '{path}': {error.Message}");
                }
            }
            return anchors;
        }

        internal static bool IsInterimCheckpointError(Exception error) =>
            error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or InvalidOperationException or MemoryPackSerializationException;
    }
}
