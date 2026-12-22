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
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Shim;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed class JournalPrefixScanner
    {
        internal const int PortableReplayEntryLimit = 1056;

        private sealed record ScannedSegment
        {
            public required JournalHeader Header { get; init; }
            public required string BaselinePath { get; init; }
            public required long Offset { get; init; }
            public required long FirstInput { get; init; }
            public required long FirstStep { get; init; }
            public required double EndOfTrainTime { get; init; }
            public required double SignalTime { get; init; }
            public required double ResetTime { get; init; }
        }

        private sealed class SegmentScan
        {
            public required JournalSegmentBaseline Baseline { get; init; }
            public required int Index { get; init; }
            public required long FirstInput { get; init; }
            public required long FirstStep { get; init; }
            public required long FirstOffset { get; init; }
            public double? GameTime { get; set; }
            public List<InterimReplayStart> Anchors { get; init; }
            public byte[] InterimDigest { get; set; }
            public JournalBatch FinalBatch { get; set; }
            public double EndOfTrainTime { get; set; } = double.PositiveInfinity;
            public double SignalTime { get; set; } = double.PositiveInfinity;
            public double ResetTime { get; set; } = double.PositiveInfinity;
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

        internal sealed class MarkerStart
        {
            public static MarkerStart Origin { get; } = FromSegment(1);
            public static MarkerStart TrustedHandoff { get; } = new MarkerStart { TrustFirstHandoff = true };

            public int Segment { get; private init; } = 1;
            public Guid? PinnedMarker { get; private init; }
            public Dictionary<Guid, List<string>> PreviousSaves { get; private init; }
            public bool TrustFirstHandoff { get; private init; }

            private MarkerStart() { }

            public static MarkerStart FromSegment(int segment) => new MarkerStart { Segment = segment };
            public static MarkerStart FromPinnedMarker(Guid marker) => new MarkerStart { PinnedMarker = marker };
            public static MarkerStart FromPreviousSave(Dictionary<Guid, List<string>> saves) => new MarkerStart { PreviousSaves = saves };
        }

        internal sealed record MarkerReplay
        {
            public required Guid CheckpointId { get; init; }
            public required Guid? ExpectedSessionId { get; init; }
            public required MarkerStart Start { get; init; }
            public bool ExportPortable { get; init; }
            public bool RequirePortableEnd { get; init; }
            public bool CollectInterimStarts { get; init; }
        }

        private sealed record ScanRequest
        {
            public MarkerReplay Replay { get; init; }
            public double RecoveryMarginSeconds { get; init; }
            public Guid? ContinueSessionId { get; init; }
            public JournalContinueSnapshot CleanClose { get; init; }
        }

        internal static Task<ValidatedJournalPrefix> ReadRecoveryToCutoffAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, double recoveryMarginSeconds, CancellationToken cancellationToken)
        {
            if (!double.IsFinite(recoveryMarginSeconds) || recoveryMarginSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(recoveryMarginSeconds));
            return ReadPlaybackPrefixAsync(retainedPairs, resolvePair, new ScanRequest { RecoveryMarginSeconds = recoveryMarginSeconds }, cancellationToken);
        }

        internal static Task<ValidatedJournalPrefix> ReadMarkerReplayAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, MarkerReplay replay, CancellationToken cancellationToken) =>
            ReadPlaybackPrefixAsync(retainedPairs, resolvePair, new ScanRequest { Replay = replay }, cancellationToken);

        private static async Task<ValidatedJournalPrefix> ReadPlaybackPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, ScanRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JournalPlaybackSpool spool = request.Replay?.ExportPortable == true ? null : new JournalPlaybackSpool();
            JournalPrefixScanner scanner = new JournalPrefixScanner(request, spool, historyHash: null, cancellationToken);
            try
            {
                try
                {
                    await scanner.ScanPrefixAsync(retainedPairs, resolvePair).ConfigureAwait(false);
                    ValidatedJournalPrefix prefix = await scanner.BuildPlaybackAsync().ConfigureAwait(false);
                    if (spool != null)
                        await spool.SealAsync(cancellationToken).ConfigureAwait(false);
                    // The returned prefix owns the spool until staging either transfers or disposes it.
                    return prefix;
                }
                finally
                {
                    await scanner.ReleaseBaselineLocksAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                spool?.Dispose();
                throw;
            }
        }

        private readonly ScanRequest request;
        private readonly JournalPlaybackSpool spool;
        private readonly List<FileStream> baselineLocks = [];
        private readonly List<InterimReplayStart> interimStarts;
        private readonly IncrementalHash historyHash;
        private readonly CancellationToken cancellationToken;
        private readonly List<ScannedSegment> segments = [];
        private readonly ImmutableArray<JournalFileExtent>.Builder portableFiles;
        private readonly HashSet<Guid> baselineIds = [];
        private readonly HashSet<Guid> seenPreviousMarkers;
        private readonly HashSet<Guid> duplicatePreviousMarkers;

        private MarkerReplay Replay => request.Replay;
        private MarkerStart Start => Replay?.Start ?? MarkerStart.Origin;
        private bool ExportPortable => Replay?.ExportPortable == true;
        private bool RequirePortableEnd => Replay?.RequirePortableEnd == true;
        private bool StartingFromHandoffOrPreviousSave => Start.TrustFirstHandoff || Start.PinnedMarker.HasValue || Start.PreviousSaves != null;

        private JournalMarkerLocation destination;
        private JournalMarkerLocation pinnedStart;
        private JournalMarkerLocation previous;
        private ReadOnlyMemory<byte> terminalFrame;
        private int legacyBatchCount;
        private long inputCount;
        private long stepCount;
        private long journalFrameBytes;
        private long lastBatch;
        private long lastSequence;
        private double horizon;
        private double routeHorizon;
        private bool recordsSteps;
        private bool incompleteTail;
        private bool historyRequiresFullReplay;
        private bool allowActivityTraffic;
        private JournalSegmentBaseline origin;
        private double? elapsedGameTime;

        private JournalPrefixScanner(ScanRequest request, JournalPlaybackSpool spool, IncrementalHash historyHash, CancellationToken cancellationToken)
        {
            this.request = request;
            this.spool = spool;
            this.historyHash = historyHash;
            this.cancellationToken = cancellationToken;
            if (spool != null && (Replay == null || Replay.CollectInterimStarts))
                interimStarts = [];
            if (ExportPortable)
                portableFiles = ImmutableArray.CreateBuilder<JournalFileExtent>();
            if (Start.PreviousSaves != null)
            {
                seenPreviousMarkers = [];
                duplicatePreviousMarkers = [];
            }
        }

        private async Task ScanPrefixAsync(IReadOnlyList<(string JournalPath, string BaselinePath)> retainedPairs, Func<string, string, (string JournalPath, string BaselinePath)> resolvePair)
        {
            ArgumentNullException.ThrowIfNull(retainedPairs);
            cancellationToken.ThrowIfCancellationRequested();

            int pairCount = retainedPairs.Count;
            if (pairCount is <= 0 or > RecoveryCatalog.MaxRetainedPairs)
                throw new ArgumentException($"Supply between 1 and {RecoveryCatalog.MaxRetainedPairs} retained journal pairs.", nameof(retainedPairs));
            if (Start.Segment < 1 || Start.Segment > pairCount)
                throw new ArgumentException("The retained chain does not contain the requested starting segment.", nameof(retainedPairs));

            for (int index = 0; index < pairCount; index++)
            {
                (string journalPath, string baselinePath) = resolvePair(retainedPairs[index].JournalPath, retainedPairs[index].BaselinePath);
                await ScanSegmentAsync(journalPath, baselinePath, index, pairCount).ConfigureAwait(false);
                if (destination != null)
                    break;
            }
        }

        private async Task ScanSegmentAsync(string journalPath, string baselinePath, int index, int pairCount)
        {
            // The selected baseline may only be known at the tip. Retain the file, not its decoded snapshot.
            FileStream baselineLock = File.Open(baselinePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            baselineLocks.Add(baselineLock);
            bool replayOnly = RecoveryBaselineHeaderCodec.ReadReplayOnly(baselineLock);
            if (replayOnly && (Replay == null || pairCount != 1 || StartingFromHandoffOrPreviousSave || ExportPortable || RequirePortableEnd || interimStarts != null || request.CleanClose != null))
                throw new InvalidDataException("A replay-only Activity journal supports only local replay from the origin to a marker.");

            JournalSegmentBaseline baseline = await JournalSegmentBaseline.ReadAsync(baselinePath, cancellationToken).ConfigureAwait(false);
            if (replayOnly && baseline.ProfileSelections.ActivityType != ActivityType.Activity)
                throw new InvalidDataException("Only authored Activity journals can be marked replay-only.");

            allowActivityTraffic |= replayOnly;
            if (origin != null && baseline.CapturesSlipperyTrackDraws != origin.CapturesSlipperyTrackDraws)
                throw new InvalidDataException("Slippery-track capture must remain consistent across retained segments.");

            if (baseline.ProfileSelections.ActivityType == ActivityType.Activity && (pairCount != 1 || StartingFromHandoffOrPreviousSave || ExportPortable || RequirePortableEnd || request.CleanClose != null))
                throw new InvalidDataException("Authored Activity journals support only one local root segment.");
            historyRequiresFullReplay |= baseline.Snapshot.Weather != WeatherType.Clear || baseline.Snapshot.AdvancedAdhesionEnabled == true;
            // A missing draw cannot be detected from the journal bytes alone.
            if (baseline.CapturesSlipperyTrackDraws || (baseline.ProfileSelections.ActivityType == ActivityType.Explorer && !baseline.Snapshot.Trains.IsDefault && baseline.Snapshot.Trains.Any(train => !train.TrainCars.IsDefault && train.TrainCars.Length == 1
                && train.TrainCars[0].LocomotiveSaveState?.DieselLocomotiveSaveState != null)))
                historyRequiresFullReplay = true;
            historyHash?.AppendData(await SHA256.HashDataAsync(baselineLock, cancellationToken).ConfigureAwait(false));
            List<InterimReplayStart> anchors = interimStarts == null || index != 0 || baseline.ProfileSelections.ActivityType == ActivityType.Activity ? null : await ReadInterimAnchorsAsync(journalPath, index + 1, cancellationToken).ConfigureAwait(false);
            SegmentScan segment = new SegmentScan
            {
                Baseline = baseline,
                Index = index,
                FirstInput = inputCount,
                FirstStep = stepCount,
                FirstOffset = spool?.Position ?? 0,
                GameTime = baseline.GameTime,
                Anchors = anchors,
                InterimDigest = anchors?.Count > 0 ? await JournalInterimCheckpoint.HashBaselineAsync(baselinePath, cancellationToken).ConfigureAwait(false) : null,
            };
            int maxFileExtents = ExportPortable ? PortableReplayEntryLimit - portableFiles.Count - 1 : 0;
            if (ExportPortable && maxFileExtents <= 0)
                throw new InvalidDataException("The selected history exceeds the portable replay file-count limit.");

            JournalScanResult scan = await JournalFile.ScanUntilAsync(journalPath, (batch, previousClock, hasSteps, frame) =>
                VisitBatchAsync(segment, batch, previousClock, hasSteps, frame), maxFileExtents, cancellationToken).ConfigureAwait(false);

            if ((RequirePortableEnd || request.CleanClose != null) && JournalFile.HasLaterContinuation(journalPath, scan.LastPart))
                throw new InvalidDataException("The selected journal contains unvalidated continuations.");

            ValidateAndAdvanceBoundary(segment, scan, baselinePath, pairCount);
        }

        private async ValueTask<bool> VisitBatchAsync(SegmentScan segment, JournalBatch batch, double previousClock, bool hasSteps, ReadOnlyMemory<byte> frame)
        {
            JournalSegmentBaseline baseline = segment.Baseline;
            if (!hasSteps && (++legacyBatchCount > CommandJournalRecovery.MaxLegacyBatches || inputCount + batch.Inputs.Length > CommandJournalRecovery.MaxLegacyInputs))
                throw new InvalidDataException("Clock-only command journals exceed the supported playback window.");

            long offset = spool?.Position ?? 0;
            segment.FinalBatch = batch;
            historyHash?.AppendData(frame.Span[^SHA256.HashSizeInBytes..]);

            if (segment.GameTime.HasValue)
            {
                double gameTime = segment.GameTime.Value;
                foreach (double step in batch.Steps)
                    gameTime += step;
                segment.GameTime = gameTime;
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
                    if (marker.CheckpointId == Start.PinnedMarker)
                    {
                        if (pinnedStart != null)
                            throw new InvalidDataException("The selected journal does not contain a unique committed starting marker.");
                        pinnedStart = LocateMarker(marker);
                    }
                    if (marker.CheckpointId == Replay?.CheckpointId)
                    {
                        if (destination != null)
                            throw new InvalidDataException("The selected journal does not contain a unique committed save marker.");
                        destination = LocateMarker(marker);
                    }
                    else if (destination == null && Start.PreviousSaves?.ContainsKey(marker.CheckpointId) == true)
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
                        case JournalCommandLimitation:
                        case AdhesionInput:
                        case CabMultiPositionInput:
                        case ExploreWeatherInput weather when weather.Weather.Type != WeatherType.Clear:
                            historyRequiresFullReplay = true;
                            break;
                        case EndOfTrainControlInput or EndOfTrainMountInput:
                            segment.EndOfTrainTime = Math.Min(segment.EndOfTrainTime, inputTime);
                            break;
                        case ExplorerSignalInput:
                            segment.SignalTime = Math.Min(segment.SignalTime, inputTime);
                            break;
                        case OutOfControlResetInput:
                            segment.ResetTime = Math.Min(segment.ResetTime, inputTime);
                            break;
                    }
                }

                JournalMarkerLocation LocateMarker(JournalSaveMarker saveMarker) => new JournalMarkerLocation
                {
                    Marker = saveMarker,
                    Position = new JournalPlaybackPosition { Offset = offset, Input = inputIndex, Step = step },
                    InputOrdinal = inputCount + inputIndex,
                    StepOrdinal = stepCount + step,
                    Segment = segment.Index,
                    JournalTime = splitTimeline ? inputTime : null,
                };
            }
            if (spool != null)
                await spool.AppendAsync(previousClock, splitTimeline ? batch.StartRouteClock : null, baseline.CapturesSlipperyTrackDraws,
                    frame, cancellationToken).ConfigureAwait(false);
            if (segment.InterimDigest != null && hasSteps && destination == null)
            {
                segment.InterimDigest = JournalInterimCheckpoint.ExtendDigest(segment.InterimDigest, frame.Span[^SHA256.HashSizeInBytes..]);
                foreach (InterimReplayStart anchor in segment.Anchors)
                {
                    if (anchor.Batch == batch.Number && segment.InterimDigest.AsSpan().SequenceEqual(anchor.Digest.AsSpan()))
                    {
                        interimStarts.Add(anchor with
                        {
                            Offset = spool.Position,
                            SegmentBaseline = baseline.BaselineId,
                            Session = baseline.SessionId,
                            Clock = batch.EndRouteClock,
                            JournalTime = splitTimeline ? batch.ClockTime : null,
                            GameTime = segment.GameTime,
                            ExternalVigilance = baseline.ExternalVigilance,
                            Route = baseline.RouteHierarchy,
                            PathId = baseline.ProfileSelections.PathId,
                            SignalCheckpointRequired = baseline.SignalCheckpoint != null,
                            CapturesSlipperyTrackDraws = baseline.CapturesSlipperyTrackDraws
                        });
                    }
                }
            }
            journalFrameBytes += frame.Length;
            inputCount += batch.Inputs.Length;
            stepCount += batch.Steps.Length;
            return destination == null;
        }

        private void ValidateAndAdvanceBoundary(SegmentScan segment, JournalScanResult scan, string baselinePath, int pairCount)
        {
            int index = segment.Index;
            JournalSegmentBaseline baseline = segment.Baseline;
            JournalBatch finalBatch = segment.FinalBatch;
            JournalHeader header = scan.Header;
            Guid? expectedSessionId = Replay?.ExpectedSessionId ?? request.ContinueSessionId;
            if (expectedSessionId.HasValue && header.SessionId != expectedSessionId.Value)
                throw new InvalidDataException("The journal session does not match the checkpoint binding.");

            if (index == 0)
                recordsSteps = scan.RecordsSteps;
            else if (recordsSteps != scan.RecordsSteps)
                throw new InvalidDataException("Retained command journals disagree on whether native steps were recorded.");
            else if (header.JournalTime.HasValue != segments[0].Header.JournalTime.HasValue)
                throw new InvalidDataException("Retained command journals disagree on whether the route clock and journal timeline are separate.");

            JournalPredecessor predecessor = header.Predecessor;

            if (index == 0 && Start.TrustFirstHandoff)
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
            elapsedGameTime = segment.GameTime;
            if (origin != null && (!string.Equals(baseline.RouteHierarchy, origin.RouteHierarchy, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(baseline.ProfileSelections.PathId, origin.ProfileSelections.PathId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Retained command journal baselines do not use the same Explore route and path.");
            origin ??= baseline;

            segments.Add(new ScannedSegment
            {
                Header = header,
                BaselinePath = baselinePath,
                Offset = segment.FirstOffset,
                FirstInput = segment.FirstInput,
                FirstStep = segment.FirstStep,
                EndOfTrainTime = segment.EndOfTrainTime,
                SignalTime = segment.SignalTime,
                ResetTime = segment.ResetTime,
            });
            if (ExportPortable)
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
                if (RequirePortableEnd && (index != pairCount - 1 || scan.ValidLength != new FileInfo(scan.LastPartPath).Length
                    || destination.InputOrdinal != inputCount - 1
                    || destination.StepOrdinal != stepCount || destination.Marker.ClockTime != routeHorizon
                    || (destination.JournalTime ?? destination.Marker.ClockTime) != horizon))
                    throw new InvalidDataException("A portable replay must end at its bound save marker.");
                if (ExportPortable)
                {
                    terminalFrame = JournalFile.EncodeMarkerBatch(finalBatch, destination.Position.Input, scan.LastBatchStartClock,
                        header.JournalTime.HasValue ? scan.LastBatchStartRouteClock : null, recordsSteps);
                    portableFiles[^1] = portableFiles[^1] with { Length = scan.LastBatchOffset };
                }
            }
        }

        private void ValidateContinueBoundary(JournalContinueSnapshot cleanClose)
        {
            JournalSegmentBaseline final = cleanClose.Baseline;
            if (incompleteTail || !recordsSteps || final.BaselineId != segments[^1].Header.BaselineId || cleanClose.SegmentCount != segments.Count || cleanClose.BatchNumber != lastBatch || cleanClose.InputSequence != lastSequence
                || final.ClockTime != routeHorizon || !elapsedGameTime.HasValue || final.GameTime != elapsedGameTime || final.ExternalVigilance != origin.ExternalVigilance || final.ProfileSelections != origin.ProfileSelections
                || !string.Equals(final.RouteHierarchy, origin.RouteHierarchy, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The Continue snapshot does not match the terminal journal boundary.");
        }

        private double RecoveryCutoff => Math.Max(segments[0].Header.JournalTime ?? segments[0].Header.ClockTime, horizon - request.RecoveryMarginSeconds);

        // A successor snapshot can contain predecessor inputs at its own clock. At equality replay from before it.
        private int SelectRecoverySegment(double cutoff) => Math.Max(0, segments.FindLastIndex(segment => (segment.Header.JournalTime ?? segment.Header.ClockTime) < cutoff));

        private int SelectMarkerSegment()
        {
            if (destination == null)
                throw new InvalidDataException("The selected journal does not contain a unique committed save marker.");

            int startSegment = Start.Segment;
            if (Start.PinnedMarker.HasValue)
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
            return startSegment - 1;
        }

        private async Task<JournalSegmentBaseline> ReadValidatedPlaybackBaselineAsync(int selectedIndex, double limit)
        {
            JournalSegmentBaseline selected = selectedIndex == 0 ? origin : await JournalSegmentBaseline.ReadAsync(segments[selectedIndex].BaselinePath, cancellationToken).ConfigureAwait(false);
            if (selected.SessionId != segments[selectedIndex].Header.SessionId || selected.BaselineId != segments[selectedIndex].Header.BaselineId
                || selected.ClockTime != segments[selectedIndex].Header.ClockTime)
                throw new InvalidDataException("The selected startup baseline changed during journal validation.");
            for (int index = selectedIndex; index < segments.Count; index++)
            {
                if (segments[index].EndOfTrainTime < limit && (!recordsSteps || !selected.GameTime.HasValue))
                    throw new InvalidDataException("End-of-train journal inputs require a retained game clock and recorded native steps.");
                if (segments[index].SignalTime < limit && (!recordsSteps || selected.SignalCheckpoint == null))
                    throw new InvalidDataException("Explore signal journal inputs require a compatible signal checkpoint and recorded native steps.");
                if (segments[index].ResetTime < limit && (!recordsSteps || selected.SignalCheckpoint == null))
                    throw new InvalidDataException("Journal out-of-control resets require a compatible signal checkpoint and recorded native steps.");
            }
            return selected;
        }

        private async Task<ValidatedJournalPrefix> BuildPlaybackAsync()
        {
            bool exact = Replay != null;
            int selectedIndex = exact ? SelectMarkerSegment() : SelectRecoverySegment(RecoveryCutoff);
            double cutoff = exact ? destination.JournalTime ?? destination.Marker.ClockTime : RecoveryCutoff;
            // At a split recovery cutoff only candidates strictly before the scheduling time are usable.
            if (!exact)
                interimStarts?.RemoveAll(anchor => anchor.JournalTime >= cutoff);
            JournalSegmentBaseline selected = await ReadValidatedPlaybackBaselineAsync(selectedIndex, exact ? double.PositiveInfinity : cutoff).ConfigureAwait(false);

            JournalPlaybackPosition playbackStart = new JournalPlaybackPosition { Offset = segments[selectedIndex].Offset };
            double? startJournalTime = segments[selectedIndex].Header.JournalTime;
            JournalPlaybackWindow leadIn = null;
            if (Start.PreviousSaves != null)
            {
                if (!recordsSteps)
                    throw new InvalidDataException("Save-to-save journal replay requires recorded native steps.");
                if (previous == null)
                    throw new InvalidDataException("No earlier linked save is present in the committed journal history.");
                if (duplicatePreviousMarkers.Contains(previous.Marker.CheckpointId))
                    throw new InvalidDataException("The selected journal does not contain a unique committed starting marker.");
                await ValidatePreviousSaveAsync(previous.Marker, Start.PreviousSaves[previous.Marker.CheckpointId]).ConfigureAwait(false);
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
                    EndJournalTime = segments[0].Header.JournalTime.HasValue ? cutoff : null,
                    // At a split recovery cutoff only the scheduling time is known until playback runs.
                    EndClock = destination?.Marker.ClockTime ?? cutoff,
                },
                LeadIn = leadIn,
                RecordsSteps = recordsSteps,
                IncompleteTail = incompleteTail,
                HistoryRequiresFullReplay = historyRequiresFullReplay,
                AllowActivityTraffic = allowActivityTraffic,
                PortableFiles = portableFiles?.ToImmutable() ?? [],
                TerminalFrame = terminalFrame,
                JournalFrameBytes = journalFrameBytes,
                InterimStarts = interimStarts?.ToImmutableArray() ?? [],
            };
        }

        private async Task ValidatePreviousSaveAsync(JournalSaveMarker marker, List<string> paths)
        {
            foreach (string path in paths.Order(StringComparer.Ordinal))
            {
                try
                {
                    (Guid sessionId, Guid markerId, GameSaveState snapshot) = await GameSaveStateExtensions.ReadMarkerCheckpointAsync(path, cancellationToken).ConfigureAwait(false);
                    if (sessionId == Replay.ExpectedSessionId && markerId == marker.CheckpointId && !snapshot.MultiplayerGame && snapshot.Viewer != null
                        && snapshot.ProfileSelections != null && JournalSegmentBaseline.IsExploreMode(snapshot.ProfileSelections.ActivityType)
                        && snapshot.Simulator?.ClockTime == marker.ClockTime
                        && await ImportedSaveFolder.ReadAsync(path, snapshot.ProfileSelections.RouteId, cancellationToken).ConfigureAwait(false) == null)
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

        internal static async Task<byte[]> HashValidatedContinueHistoryAsync(string folder, Guid sessionId, JournalContinueSnapshot close,
            Func<string, string, (string JournalPath, string BaselinePath)> resolvePair, CancellationToken cancellationToken)
        {
            using (IncrementalHash historyHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                JournalPrefixScanner scanner = new JournalPrefixScanner(new ScanRequest { ContinueSessionId = sessionId, CleanClose = close },
                    spool: null, historyHash, cancellationToken);
                try
                {
                    await scanner.ScanPrefixAsync(RecoveryCatalog.DiscoverSessionPairs(folder), resolvePair).ConfigureAwait(false);
                    scanner.ValidateContinueBoundary(close);
                    // Continue does not play back the history, but still validates the same baseline and inputs as recovery to the tip.
                    double cutoff = scanner.RecoveryCutoff;
                    await scanner.ReadValidatedPlaybackBaselineAsync(scanner.SelectRecoverySegment(cutoff), cutoff).ConfigureAwait(false);
                    return historyHash.GetHashAndReset();
                }
                finally
                {
                    await scanner.ReleaseBaselineLocksAsync().ConfigureAwait(false);
                }
            }
        }

        private async Task ReleaseBaselineLocksAsync()
        {
            foreach (FileStream baselineLock in baselineLocks)
                await baselineLock.DisposeAsync().ConfigureAwait(false);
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