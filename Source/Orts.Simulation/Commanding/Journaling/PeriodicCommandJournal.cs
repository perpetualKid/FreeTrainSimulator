using System;
using System.Collections.Immutable;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Recovery;

namespace Orts.Simulation.Commanding.Journaling
{

    internal sealed record CommandJournalStopResult
    {
        /// <summary>The clean or first terminal outcome of the managed recording.</summary>
        public required CommandJournalStopReason Reason { get; init; }

        /// <summary>Accepted inputs without durable acknowledgement; failed I/O can leave unacknowledged bytes on disk.</summary>
        public required int UnpersistedInputCount { get; init; }

        public required int FinalBatchInputCount { get; init; }
    }

    // Simulation owns mutable state. A single worker cycle sees only the frozen batch and writer.
    internal sealed class PeriodicCommandJournal
    {
        private static readonly TimeSpan commitInterval = TimeSpan.FromSeconds(10);
        private const int batchThreshold = 256;
        private const int stepBatchThreshold = 2048;
        private const int maxFailedCycles = 3;
        // Even maximum-sized frames fit the portable entry limit at this threshold.
        private const int batchesPerJournalFile = 32;

        private readonly FileStream stream;
        private readonly JournalFile writer;
        private readonly TimeProvider timeProvider;
        private readonly Lock submissionGate = new Lock();
        private readonly int retainedPairCount;
        private List<IJournalInput> pending = new List<IJournalInput>();
        private List<IJournalInput> frozen;
        private List<double> pendingSteps = [];
        private List<int> pendingPositions = [];
        private List<double> frozenSteps;
        private List<int> frozenPositions;
        private Task<Exception> writeCycle;
        private Task interimPublication;
        private int interimSlot;
        private ImmutableArray<byte> frozenInterim;
        private byte[] interimPrefixDigest;
        private long lastCycleStarted;
        private double frozenClock;
        private double acknowledgedClock;
        private int acknowledgedBatchCount;
        private int acknowledgedInputCount;
        private int failedCycles;
        private readonly Dictionary<JournalSaveMarker, TaskCompletionSource<bool>> markerAcknowledgements = new(ReferenceEqualityComparer.Instance);
        private int failure;
        private readonly HashSet<string> reportedSkippedCommands = new(StringComparer.Ordinal);
        private volatile bool finished;
        private Task<CommandJournalStopResult> stop;

        internal CommandJournalStopReason? Failure
        {
            get
            {
                int reason = Volatile.Read(ref failure);
                return reason == 0 ? null : (CommandJournalStopReason)reason;
            }
        }

        internal Task<bool> RecordSaveMarkerUntilDurable(JournalSaveMarker marker)
        {
            lock (submissionGate)
            {
                if (stop != null)
                    return Task.FromResult(false);
                CollectCompletedCycle();
                if (!TryRecordSaveMarker(marker))
                    return Task.FromResult(false);
                TaskCompletionSource<bool> acknowledgement = new(TaskCreationOptions.RunContinuationsAsynchronously);
                markerAcknowledgements.Add(marker, acknowledgement);
                return acknowledgement.Task;
            }
        }

        private void CompleteMarkerAcknowledgements(List<IJournalInput> inputs, bool durable)
        {
            if (inputs == null || markerAcknowledgements.Count == 0)
                return;
            foreach (IJournalInput input in inputs)
            {
                if (input is JournalSaveMarker marker && markerAcknowledgements.Remove(marker, out TaskCompletionSource<bool> acknowledgement))
                    acknowledgement.SetResult(durable);
            }
        }

        private void RejectMarkerAcknowledgements()
        {
            foreach (TaskCompletionSource<bool> acknowledgement in markerAcknowledgements.Values)
                acknowledgement.SetResult(false);
            markerAcknowledgements.Clear();
        }

        internal bool Stopped => finished;
        internal Guid SessionId => writer.Header.SessionId;
        internal Guid BaselineId => writer.Header.BaselineId;
        internal bool InterimEnabled => interimPrefixDigest != null;

        internal void EnableInterimCheckpoints(byte[] baselineDigest) => interimPrefixDigest = baselineDigest;
        internal bool CanAddRetainedPair => retainedPairCount < RecoveryCatalog.MaxRetainedPairs;

        internal bool HasLowRetentionHeadroom(double clock)
        {
            lock (submissionGate)
            {
                if (stop != null || failure != 0)
                    return false;
                if (HasLowHeadroom(retainedPairCount, RecoveryCatalog.MaxRetainedPairs))
                    return true;
                if (writer.RecordsSteps)
                    return false;

                // A completed but uncollected write is still counted as frozen. A live boundary
                // reserves a separate batch only when it has data or advances beyond that boundary.
                bool pendingBoundary = pending.Count > 0 || pendingSteps.Count > 0 || clock != (frozen != null ? frozenClock : acknowledgedClock);
                int reservedBatches = acknowledgedBatchCount + (frozen != null ? 1 : 0) + (pendingBoundary ? 1 : 0);
                int reservedInputs = acknowledgedInputCount + (frozen?.Count ?? 0) + pending.Count;
                return HasLowHeadroom(reservedBatches, CommandJournalRecovery.MaxLegacyBatches)
                    || HasLowHeadroom(reservedInputs, CommandJournalRecovery.MaxLegacyInputs);
            }
        }

        // Warn once at least seven eighths of a retained budget is in use.
        private static bool HasLowHeadroom(int reserved, int limit) => reserved >= limit - limit / 8;

        internal (JournalPredecessor Predecessor, RetainedJournalUsage Usage) GetDrainedBoundary(double clock) => finished && !Failure.HasValue
            ? (writer.GetDrainedBoundary(clock), new RetainedJournalUsage
            {
                PairCount = retainedPairCount,
                BatchCount = acknowledgedBatchCount,
                InputCount = acknowledgedInputCount,
            })
            : throw new InvalidOperationException("A predecessor boundary requires a clean journal drain.");

        // The caller disposes the stream if startup fails before it publishes the recording.
        internal static Task<PeriodicCommandJournal> StartAsync(FileStream stream, Guid sessionId, Guid baselineId, double clock,
            TimeProvider timeProvider, CancellationToken cancellationToken) => StartAsync(stream, sessionId, baselineId, clock, null, RetainedJournalUsage.Empty, timeProvider, cancellationToken);

        internal static async Task<PeriodicCommandJournal> StartAsync(FileStream stream, Guid sessionId, Guid baselineId, double clock,
            JournalPredecessor predecessor, RetainedJournalUsage priorUsage, TimeProvider timeProvider, CancellationToken cancellationToken)
            => await StartAsync(stream, sessionId, baselineId, clock, predecessor, priorUsage, false, false, timeProvider, cancellationToken).ConfigureAwait(false);

        internal static Task<PeriodicCommandJournal> StartAsync(FileStream stream, Guid sessionId, Guid baselineId, double clock,
            JournalPredecessor predecessor, RetainedJournalUsage priorUsage, bool recordsSteps, bool shortRollover, TimeProvider timeProvider, CancellationToken cancellationToken)
            => StartAsync(stream, sessionId, baselineId, clock, predecessor, priorUsage, recordsSteps, shortRollover, timeProvider, null, cancellationToken);

        internal static async Task<PeriodicCommandJournal> StartAsync(FileStream stream, Guid sessionId, Guid baselineId, double clock,
            JournalPredecessor predecessor, RetainedJournalUsage priorUsage, bool recordsSteps, bool shortRollover, TimeProvider timeProvider,
            double? journalTime, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(timeProvider);
            ArgumentNullException.ThrowIfNull(priorUsage);
            if (priorUsage.PairCount >= RecoveryCatalog.MaxRetainedPairs)
                throw new InvalidOperationException("The retained command journal segment limit has been reached.");
            bool rolloverEnabled = recordsSteps && OperatingSystem.IsWindows();
            JournalFile writer = await JournalFile.CreateAsync(stream, sessionId, baselineId, clock, predecessor, recordsSteps,
                rolloverEnabled ? batchesPerJournalFile : int.MaxValue, rolloverEnabled && shortRollover ? timeProvider : null, journalTime, cancellationToken).ConfigureAwait(false);
            return new PeriodicCommandJournal(stream, writer, timeProvider, journalTime ?? clock, priorUsage);
        }

        private PeriodicCommandJournal(FileStream stream, JournalFile writer, TimeProvider timeProvider, double clock, RetainedJournalUsage priorUsage)
        {
            this.stream = stream;
            this.writer = writer;
            this.timeProvider = timeProvider;
            retainedPairCount = priorUsage.PairCount + 1;
            acknowledgedBatchCount = priorUsage.BatchCount;
            acknowledgedInputCount = priorUsage.InputCount;
            acknowledgedClock = clock;
            lastCycleStarted = timeProvider.GetTimestamp();
        }

        internal void Record(IJournalInput input)
        {
            lock (submissionGate)
            {
                if (stop != null)
                    return;
                CollectCompletedCycle();
                if (failure != 0)
                    return;
                int bufferedInputs = pending.Count + (frozen?.Count ?? 0);
                if (!CanFreezeBatch || (!writer.RecordsSteps && acknowledgedInputCount + bufferedInputs >= CommandJournalRecovery.MaxLegacyInputs))
                    Invalidate(CommandJournalStopReason.RetentionLimitReached);
                else if (bufferedInputs >= JournalFile.MaxInputsPerBatch)
                    Invalidate(CommandJournalStopReason.Overflow);
                else
                    AddInput(input);
            }
        }

        internal bool TryRecordSaveMarker(JournalSaveMarker marker)
        {
            lock (submissionGate)
            {
                if (stop != null)
                    return false;
                CollectCompletedCycle();
                int bufferedInputs = pending.Count + (frozen?.Count ?? 0);
                // Optional markers must leave space for the next driving input.
                if (failure != 0 || !CanFreezeBatch || (!writer.RecordsSteps && acknowledgedInputCount + bufferedInputs >= CommandJournalRecovery.MaxLegacyInputs - 1)
                    || bufferedInputs >= JournalFile.MaxInputsPerBatch - 1)
                {
                    Trace.TraceWarning($"Recovery journal did not accept save marker {marker.CheckpointId:N} for session {SessionId:N}.");
                    return false;
                }
                AddInput(marker);
                return true;
            }
        }

        private void AddInput(IJournalInput input)
        {
            pending.Add(input);
            if (writer.RecordsSteps)
                pendingPositions.Add(pendingSteps.Count);
        }

        internal void RecordStep(double duration) => RecordStepWithSlipperyTrackDraws(duration, null);

        internal void RecordStepWithSlipperyTrackDraws(double duration, List<JournalSlipperyTrackDraw> draws)
        {
            lock (submissionGate)
            {
                if (stop != null || !writer.RecordsSteps)
                    return;
                CollectCompletedCycle();
                if (failure != 0)
                    return;
                int bufferedSteps = pendingSteps.Count + (frozenSteps?.Count ?? 0);
                int bufferedInputs = pending.Count + (frozen?.Count ?? 0);
                if (bufferedSteps >= JournalFile.MaxStepsPerBatch || (draws?.Count ?? 0) > JournalFile.MaxInputsPerBatch - bufferedInputs)
                    Invalidate(CommandJournalStopReason.Overflow);
                else
                {
                    if (draws != null)
                    {
                        foreach (JournalSlipperyTrackDraw draw in draws)
                            AddInput(draw);
                    }
                    pendingSteps.Add(duration);
                }
            }
        }

        internal void CommitAtBoundary(double clock) => CommitAtBoundaryWithInterim(clock, null, false);

        internal void CommitAtBoundaryWithInterim(double clock, Func<ImmutableArray<byte>> captureInterim, bool saveBoundary)
        {
            long now = timeProvider.GetTimestamp();
            lock (submissionGate)
            {
                if (stop != null)
                    return;
                CollectCompletedCycle();
                if (writeCycle != null)
                    return;
                ImmutableArray<byte> interim = default;
                bool intervalElapsed = timeProvider.GetElapsedTime(lastCycleStarted, now) >= commitInterval;
                if (frozen == null)
                {
                    if (failure == 0 && InterimEnabled && (pendingSteps.Count > 0 || saveBoundary && pending.Count > 0)
                        && (interimPublication == null || interimPublication.IsCompleted))
                        interim = captureInterim?.Invoke() ?? default;
                    bool inputBudgetFilled = !writer.RecordsSteps && pending.Count > 0 && acknowledgedInputCount + pending.Count == CommandJournalRecovery.MaxLegacyInputs;
                    if (failure != 0 || !HasPendingBoundary(clock)
                        || (interim.IsDefault && markerAcknowledgements.Count == 0 && pending.Count < batchThreshold && pendingSteps.Count < stepBatchThreshold && !inputBudgetFilled
                            && !intervalElapsed && !writer.DevelopmentRolloverDue(pending.Count)))
                        return;
                    if (!TryFreezeBatch(clock))
                        return;
                    frozenInterim = interim;
                }
                else if (!intervalElapsed || !CanRetryFrozenBatch)
                {
                    // Buffered inputs cannot force an early retry of a failed cycle.
                    return;
                }

                lastCycleStarted = now;
                SubmitWriteCycle();
            }
        }

        internal void NoteSkippedCommand(double clock, string command)
        {
            lock (submissionGate)
            {
                if (stop != null || failure != 0)
                    return;
                if (string.IsNullOrWhiteSpace(command))
                    command = "<unspecified>";
                if (!reportedSkippedCommands.Add(command))
                    return;

                // Replay needs only the first gap; diagnostics need each distinct command.
                if (reportedSkippedCommands.Count == 1)
                    Record(new JournalCommandLimitation { ClockTime = clock });
                Trace.TraceWarning(FormattableString.Invariant(
                    $"Recovery recording skipped an unsupported command: session={SessionId:N}; command={command}; clock={clock:R}. Replay and recovery may differ from the original drive."));
            }
        }

        internal void Invalidate(CommandJournalStopReason reason) => Invalidate(reason, null);

        internal void Invalidate(CommandJournalStopReason reason, string command)
        {
            lock (submissionGate)
            {
                if (failure == 0 && !finished)
                {
                    Volatile.Write(ref failure, (int)reason);
                    CompleteMarkerAcknowledgements(pending, false);
                    if (writeCycle == null)
                        CompleteMarkerAcknowledgements(frozen, false);
                    string commandField = command == null ? string.Empty : $"; command={command}";
                    Trace.TraceWarning(FormattableString.Invariant(
                        $"Recovery recording stopped early: session={SessionId:N}; journal='{stream.Name}'; reason={reason}{commandField}; last acknowledged clock={acknowledgedClock:R}."));
                }
            }
        }

        // The frozen batch already reserves a slot, even if a retry has not been acknowledged.
        private bool CanFreezeBatch => writer.RecordsSteps || acknowledgedBatchCount + (frozen != null ? 1 : 0) < CommandJournalRecovery.MaxLegacyBatches;

        private bool HasPendingBoundary(double clock) => pending.Count > 0 || pendingSteps.Count > 0 || clock != acknowledgedClock;

        // A limit stop still allows a previously validated boundary to finish; never publish the live buffer after a stop.
        private bool CanRetryFrozenBatch => (failure == 0 || failure == (int)CommandJournalStopReason.RetentionLimitReached) && failedCycles < maxFailedCycles;

        private bool TryFreezeBatch(double clock)
        {
            if (!CanFreezeBatch)
            {
                Invalidate(CommandJournalStopReason.RetentionLimitReached);
                return false;
            }
            frozen = pending;
            frozenSteps = pendingSteps;
            frozenPositions = pendingPositions;
            frozenClock = clock;
            pending = new List<IJournalInput>();
            pendingSteps = [];
            pendingPositions = [];
            return true;
        }

        // Called under submissionGate. Only the queued worker touches the stream.
        private void SubmitWriteCycle()
        {
            IReadOnlyList<IJournalInput> batch = frozen;
            List<double> steps = frozenSteps;
            List<int> positions = frozenPositions;
            double clock = frozenClock;
            ImmutableArray<byte> interim = frozenInterim;
            writeCycle = Task.Run(async () =>
            {
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (writer.HasPendingBatch)
                            await writer.RetryPendingAsync(CancellationToken.None).ConfigureAwait(false);
                        else if (writer.RecordsSteps)
                            await writer.AppendAsync(clock, batch, steps, positions, CancellationToken.None).ConfigureAwait(false);
                        else
                            await writer.AppendAsync(clock, batch, CancellationToken.None).ConfigureAwait(false);
                        if (InterimEnabled)
                            interimPrefixDigest = JournalInterimCheckpoint.ExtendDigest(interimPrefixDigest, writer.LastCommitChecksum);
                        if (!interim.IsDefault)
                        {
                            JournalInterimCheckpoint checkpoint = new JournalInterimCheckpoint
                            {
                                Batch = writer.NextBatchNumber - 1,
                                PrefixDigest = ImmutableArray.CreateRange(interimPrefixDigest),
                                Snapshot = interim,
                            };
                            interimPublication = Task.Run(async () =>
                            {
                                try
                                {
                                    await checkpoint.PublishAsync(stream.Name, interimSlot).ConfigureAwait(false);
                                    interimSlot = (interimSlot + 1) % JournalInterimCheckpoint.SlotCount;
                                }
                                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or MemoryPack.MemoryPackSerializationException)
                                {
                                    Trace.TraceWarning($"Could not publish an interim journal checkpoint: {error.Message}");
                                }
                            });
                        }
                        return null;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ObjectDisposedException)
                    {
                        if (attempt == 1)
                            return error;
                    }
                }
            });
        }

        private void CollectCompletedCycle()
        {
            if (writeCycle?.IsCompleted != true)
                return;
            Exception error = writeCycle.GetAwaiter().GetResult();
            writeCycle = null;
            if (error == null)
            {
                acknowledgedClock = frozenClock;
                if (!writer.RecordsSteps)
                {
                    acknowledgedBatchCount++;
                    acknowledgedInputCount += frozen.Count;
                }
                CompleteMarkerAcknowledgements(frozen, true);
                frozen = null;
                frozenSteps = null;
                frozenPositions = null;
                frozenInterim = default;
                failedCycles = 0;
            }
            else
            {
                Trace.TraceWarning($"Command journal write cycle failed: {error}");
                if (++failedCycles == maxFailedCycles)
                    Invalidate(CommandJournalStopReason.WriteFailure);
                if (failure != 0 && !CanRetryFrozenBatch)
                    RejectMarkerAcknowledgements();
            }
        }

        internal Task<CommandJournalStopResult> StopAsync(double clock)
        {
            lock (submissionGate)
                return stop ??= Task.Run(() => DrainAsync(clock));
        }

        private async Task<CommandJournalStopResult> DrainAsync(double clock)
        {
            int finalBatchInputCount = 0;
            try
            {
                if (writeCycle != null)
                    await JoinWriteCycleAsync().ConfigureAwait(false);

                // A healthy session drains the retained retry, then the final boundary.
                // A limit stop may finish the frozen boundary, but never publishes its live buffer.
                if (TrySubmitFinalCycle(clock, true))
                    await JoinFinalCycleAsync().ConfigureAwait(false);
                if (TrySubmitFinalCycle(clock, false))
                {
                    int inputCount = frozen.Count;
                    await JoinFinalCycleAsync().ConfigureAwait(false);
                    if (frozen == null)
                        finalBatchInputCount = inputCount;
                }
                if (interimPublication != null)
                    await interimPublication.ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Command journal close failed: {error}");
                    Invalidate(CommandJournalStopReason.WriteFailure);
                }
                finally
                {
                    lock (submissionGate)
                        RejectMarkerAcknowledgements();
                }
            }

            lock (submissionGate)
            {
                int unpersistedInputs = pending.Count + (frozen?.Count ?? 0);
                pending.Clear();
                pendingSteps.Clear();
                pendingPositions.Clear();
                frozen = null;
                frozenSteps = null;
                frozenPositions = null;
                finished = true;
                return new CommandJournalStopResult
                {
                    Reason = (CommandJournalStopReason)failure,
                    UnpersistedInputCount = unpersistedInputs,
                    FinalBatchInputCount = finalBatchInputCount,
                };
            }
        }

        private bool TrySubmitFinalCycle(double clock, bool retryOnly)
        {
            lock (submissionGate)
            {
                if (retryOnly)
                {
                    if (frozen == null || !CanRetryFrozenBatch)
                        return false;
                }
                else
                {
                    if (failure != 0 || !HasPendingBoundary(clock) || !TryFreezeBatch(clock))
                        return false;
                }

                SubmitWriteCycle();
                return true;
            }
        }

        private async Task JoinWriteCycleAsync()
        {
            await writeCycle.ConfigureAwait(false);
            lock (submissionGate)
                CollectCompletedCycle();
        }

        private async Task JoinFinalCycleAsync()
        {
            await JoinWriteCycleAsync().ConfigureAwait(false);
            if (frozen != null)
                Invalidate(CommandJournalStopReason.WriteFailure);
        }
    }
}