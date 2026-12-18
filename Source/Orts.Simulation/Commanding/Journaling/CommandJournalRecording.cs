using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Observes and stops the recording returned by <see cref="CommandLog.StartCommandJournalRecordingAsync"/>.</summary>
    public sealed class CommandJournalRecording
    {
        private readonly PeriodicCommandJournal journal;
        private readonly Func<Task<CommandJournalStopResult>> drain;
        private readonly Lock stopGate = new Lock();
        private Task<CommandJournalDrainResult> stop;

        internal CommandJournalRecording(PeriodicCommandJournal journal, Func<Task<CommandJournalStopResult>> drain)
        {
            this.journal = journal;
            this.drain = drain;
        }

        /// <summary>Whether this recording stopped accepting input because of a terminal failure.</summary>
        public bool RecordingFailed => journal.Failure.HasValue;

        /// <summary>Whether recording stopped to keep the retained journal within the supported recovery window.</summary>
        public bool RetentionLimitReached => journal.Failure == CommandJournalStopReason.RetentionLimitReached;

        /// <summary>Whether an active recording has reserved at least seven eighths of any retained history budget.</summary>
        public bool HasLowRetentionHeadroom(double clock) => journal.HasLowRetentionHeadroom(clock);

        /// <summary>Whether this recording is still accepting input, including after a rejected handoff.</summary>
        public bool RecordingActive
        {
            get
            {
                lock (stopGate)
                    return stop == null && !RecordingFailed;
            }
        }

        /// <summary>Stops this recording and waits for the final drain. Repeated calls return the same result.</summary>
        /// <remarks>Call only once simulation updates have stopped. The drain does not cancel an in-flight write.</remarks>
        public Task<CommandJournalDrainResult> StopAsync()
        {
            lock (stopGate)
                return stop ??= DrainAsync();
        }

        private async Task<CommandJournalDrainResult> DrainAsync()
        {
            CommandJournalStopResult result = await drain().ConfigureAwait(false);
            bool completedCleanly = result.Reason == CommandJournalStopReason.Clean;
            if (!completedCleanly)
                Trace.TraceWarning($"Command journal closed: {result.Reason}; inputs without durable acknowledgement: {result.UnpersistedInputCount}.");
            return new CommandJournalDrainResult
            {
                CompletedCleanly = completedCleanly,
                UnacknowledgedInputCount = result.UnpersistedInputCount,
                FinalBatchInputCount = result.FinalBatchInputCount,
            };
        }
    }
}