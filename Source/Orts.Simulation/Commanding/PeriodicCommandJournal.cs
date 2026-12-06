using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Orts.Simulation.Commanding
{

    internal readonly struct CommandJournalStopResult
    {
        /// <summary>The clean or first terminal outcome of the managed recording.</summary>
        public CommandJournalStopReason Reason { get; }

        /// <summary>Accepted inputs without durable acknowledgement; failed I/O can leave unacknowledged bytes on disk.</summary>
        public int UnpersistedInputCount { get; }

        public int FinalBatchInputCount { get; }

        internal CommandJournalStopResult(CommandJournalStopReason reason, int unpersistedInputCount, int finalBatchInputCount)
        {
            Reason = reason;
            UnpersistedInputCount = unpersistedInputCount;
            FinalBatchInputCount = finalBatchInputCount;
        }
    }

    // Simulation owns mutable state. A single worker cycle sees only the frozen batch and writer.
    internal sealed class PeriodicCommandJournal
    {
        private static readonly TimeSpan commitInterval = TimeSpan.FromSeconds(10);
        private const int batchThreshold = 256;
        private const int maxFailedCycles = 3;

        private readonly FileStream stream;
        private readonly ReplayJournalFile writer;
        private readonly TimeProvider timeProvider;
        private readonly Lock submissionGate = new Lock();
        private List<IReplayJournalInput> pending = new List<IReplayJournalInput>();
        private List<IReplayJournalInput> frozen;
        private Task<Exception> writeCycle;
        private long lastCycleStarted;
        private double frozenClock;
        private double acknowledgedClock;
        private int failedCycles;
        private int failure;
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

        internal bool Stopped => finished;
        internal Guid SessionId => writer.Header.SessionId;

        internal ReplayJournalPredecessor GetDrainedBoundary(double clock) => finished && !Failure.HasValue
            ? writer.GetDrainedBoundary(clock)
            : throw new InvalidOperationException("A predecessor boundary requires a clean journal drain.");

        // The caller disposes the stream if startup fails before it publishes the recording.
        internal static Task<PeriodicCommandJournal> StartAsync(FileStream stream, Guid sessionId, Guid baselineId, double clock,
            TimeProvider timeProvider, CancellationToken cancellationToken) => StartAsync(stream, sessionId, baselineId, clock, null, timeProvider, cancellationToken);

        internal static async Task<PeriodicCommandJournal> StartAsync(FileStream stream, Guid sessionId, Guid baselineId, double clock, ReplayJournalPredecessor predecessor, TimeProvider timeProvider, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(timeProvider);
            ReplayJournalFile writer = await ReplayJournalFile.CreateAsync(stream, sessionId, baselineId, clock, predecessor, cancellationToken).ConfigureAwait(false);
            return new PeriodicCommandJournal(stream, writer, timeProvider, clock);
        }

        private PeriodicCommandJournal(FileStream stream, ReplayJournalFile writer, TimeProvider timeProvider, double clock)
        {
            this.stream = stream;
            this.writer = writer;
            this.timeProvider = timeProvider;
            acknowledgedClock = clock;
            lastCycleStarted = timeProvider.GetTimestamp();
        }

        internal void Record(IReplayJournalInput input)
        {
            CollectCompletedCycle();
            lock (submissionGate)
            {
                if (failure != 0 || stop != null)
                    return;
                if (pending.Count + (frozen?.Count ?? 0) >= ReplayJournalFile.MaxInputsPerBatch)
                    Volatile.Write(ref failure, (int)CommandJournalStopReason.Overflow);
                else
                    pending.Add(input);
            }
        }

        internal void CommitAtBoundary(double clock)
        {
            CollectCompletedCycle();
            long now = timeProvider.GetTimestamp();
            bool intervalElapsed = timeProvider.GetElapsedTime(lastCycleStarted, now) >= commitInterval;
            lock (submissionGate)
            {
                if (failure != 0 || stop != null || writeCycle != null)
                    return;
                if (frozen == null)
                {
                    if (pending.Count < batchThreshold && (!intervalElapsed || (pending.Count == 0 && clock == acknowledgedClock)))
                        return;
                    FreezeBatch(clock);
                }
                else if (!intervalElapsed)
                {
                    // Buffered inputs cannot force an early retry of a failed cycle.
                    return;
                }

                lastCycleStarted = now;
                SubmitWriteCycle();
            }
        }

        internal void Invalidate(CommandJournalStopReason reason)
        {
            lock (submissionGate)
            {
                if (failure == 0 && !finished)
                    Volatile.Write(ref failure, (int)reason);
            }
        }

        private void FreezeBatch(double clock)
        {
            frozen = pending;
            frozenClock = clock;
            pending = new List<IReplayJournalInput>();
        }

        // Called under submissionGate. Only the queued worker touches the stream.
        private void SubmitWriteCycle()
        {
            IReadOnlyList<IReplayJournalInput> batch = frozen;
            double clock = frozenClock;
            writeCycle = Task.Run(async () =>
            {
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (writer.HasPendingBatch)
                            await writer.RetryPendingAsync(CancellationToken.None).ConfigureAwait(false);
                        else
                            await writer.AppendAsync(clock, batch, CancellationToken.None).ConfigureAwait(false);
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
                frozen = null;
                failedCycles = 0;
            }
            else
            {
                Trace.TraceWarning($"Command journal write cycle failed: {error}");
                if (++failedCycles == maxFailedCycles)
                    Invalidate(CommandJournalStopReason.WriteFailure);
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

                // A healthy session drains the retained retry, then the final boundary. A terminal
                // session only joins an already-submitted safe batch; never publish its live buffer.
                if (TrySubmitFinalCycle(clock, true))
                    await JoinFinalCycleAsync().ConfigureAwait(false);
                if (TrySubmitFinalCycle(clock, false))
                {
                    int inputCount = frozen.Count;
                    await JoinFinalCycleAsync().ConfigureAwait(false);
                    if (frozen == null)
                        finalBatchInputCount = inputCount;
                }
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
            }

            lock (submissionGate)
            {
                int unpersistedInputs = pending.Count + (frozen?.Count ?? 0);
                pending.Clear();
                frozen = null;
                finished = true;
                return new CommandJournalStopResult((CommandJournalStopReason)failure, unpersistedInputs, finalBatchInputCount);
            }
        }

        private bool TrySubmitFinalCycle(double clock, bool retryOnly)
        {
            lock (submissionGate)
            {
                if (failure != 0)
                    return false;
                if (retryOnly)
                {
                    if (frozen == null)
                        return false;
                }
                else
                {
                    if (pending.Count == 0 && clock == acknowledgedClock)
                        return false;
                    FreezeBatch(clock);
                }

                SubmitWriteCycle();
                return true;
            }
        }

        private async Task JoinWriteCycleAsync()
        {
            await writeCycle.ConfigureAwait(false);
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