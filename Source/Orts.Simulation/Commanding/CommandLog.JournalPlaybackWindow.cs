using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private const int journalFrameBudget = 8;
        private JournalWindowReader journalWindowReader;
        private JournalPlaybackSpool ownedJournalSpool;
        private bool journalReadPending;
        internal bool HasPendingJournalPlaybackRead => journalReadPending;
        internal long JournalPlaybackProgress { get; private set; }

        internal Task WaitForPendingJournalPlaybackDataAsync(CancellationToken cancellationToken) => journalReadPending
            ? journalWindowReader.PendingRead.WaitAsync(cancellationToken)
            : Task.CompletedTask;

        internal void AbortJournalPlayback()
        {
            if (journalWindowReader == null)
                return;
            ReleaseJournalPlaybackData();
            failed = true;
            Status = ReplayPlaybackState.Failed;
        }

        private void ReleaseJournalPlaybackData()
        {
            ClearStagedSlipperyTrackDraws();
            if (journalWindowReader != null)
            {
                journalWindowReader.AbandonRead();
                journalWindowReader = null;
                journalReadPending = false;
                replayCommands.Clear();
                recordedJournalPlayback = null;
            }
            ownedJournalSpool?.Dispose();
            ownedJournalSpool = null;
        }

        private async Task BeginJournalWindowAsync(JournalPlaybackSpool spool, JournalPlaybackWindow window, bool recordsSteps, bool exact, CancellationToken cancellationToken)
        {
            ReplayEntryBuffer boundary = new ReplayEntryBuffer();
            boundary.Add(new JournalPlaybackBoundary(window.EndClock));
            BeginReplay(boundary, !exact, 0);
            if (recordsSteps)
                recordedJournalPlayback = new RecordedJournalPlayback([], [], Simulator.ClockTime, window.StartJournalTime, window.EndJournalTime);
            if (!exact && window.EndJournalTime.HasValue)
                cutoffClock = window.EndJournalTime.Value;
            journalWindowReader = new JournalWindowReader(spool, window, recordsSteps, exact);
            if (journalWindowReader.PendingRead != null)
                await journalWindowReader.PendingRead.WaitAsync(cancellationToken).ConfigureAwait(false);
            int budget = 1;
            _ = TryLoadJournalChunk(ref budget);
        }

        private bool TryLoadJournalChunk(ref int framesRemaining)
        {
            journalReadPending = journalWindowReader.PendingRead != null && !journalWindowReader.PendingRead.IsCompleted;
            if (framesRemaining == 0 || journalReadPending)
            {
                workBudgetPending = true;
                return false;
            }
            framesRemaining--;
            journalWindowReader.LoadChunk(out replayCommands, out ImmutableArray<double> steps, out ImmutableArray<int> positions, out bool capturesSlipperyTrackDraws);
            recordedJournalPlayback?.SetChunk(steps, positions, capturesSlipperyTrackDraws);
            JournalPlaybackProgress++;
            return true;
        }

        private sealed class JournalWindowReader
        {
            private readonly JournalPlaybackSpool spool;
            private readonly JournalPlaybackWindow window;
            private readonly bool recordsSteps;
            private readonly bool exact;
            private JournalPlaybackPosition position;

            internal Task<(JournalBatch Batch, long NextOffset)> PendingRead { get; private set; }
            internal bool Finished { get; private set; }

            internal JournalWindowReader(JournalPlaybackSpool spool, JournalPlaybackWindow window, bool recordsSteps, bool exact)
            {
                this.spool = spool;
                this.window = window;
                this.recordsSteps = recordsSteps;
                this.exact = exact;
                position = window.Start;
                Prefetch();
            }

            private void Prefetch()
            {
                if (position.Offset < window.End.Offset || (position.Offset == window.End.Offset && (window.End.Input > 0 || window.End.Step > 0)))
                    PendingRead = spool.ReadAsync(position.Offset, recordsSteps, CancellationToken.None);
            }

            internal void LoadChunk(out ReplayEntryBuffer entries, out ImmutableArray<double> steps, out ImmutableArray<int> positions, out bool capturesSlipperyTrackDraws)
            {
                entries = new ReplayEntryBuffer();
                steps = [];
                capturesSlipperyTrackDraws = false;
                ImmutableArray<int>.Builder inputPositions = ImmutableArray.CreateBuilder<int>();
                bool terminal = PendingRead == null;
                if (!terminal)
                {
                    // The scheduler checks completion first; a failed check must surface rather than look like EOF.
                    (JournalBatch batch, long nextOffset) = PendingRead.GetAwaiter().GetResult();
                    capturesSlipperyTrackDraws = batch.CapturesSlipperyTrackDraws;
                    PendingRead = null;
                    bool endFrame = position.Offset == window.End.Offset;
                    int lastInput = endFrame ? window.End.Input : batch.Inputs.Length;
                    int lastStep = endFrame ? window.End.Step : batch.Steps.Length;
                    if ((!endFrame && nextOffset > window.End.Offset) || position.Input > lastInput || lastInput > batch.Inputs.Length
                        || position.Step > lastStep || lastStep > batch.Steps.Length)
                        throw new InvalidDataException("Invalid validated journal playback range.");
                    for (int index = position.Input; index < lastInput; index++)
                    {
                        IJournalInput input = batch.Inputs[index];
                        if (input is JournalSaveMarker || (!exact && !window.EndJournalTime.HasValue && input.ClockTime >= window.EndClock))
                            continue;
                        entries.Add(input);
                        if (recordsSteps)
                            inputPositions.Add(batch.InputStepPositions[index] - position.Step);
                    }
                    if (recordsSteps)
                        steps = position.Step == 0 && lastStep == batch.Steps.Length ? batch.Steps : batch.Steps[position.Step..lastStep];
                    terminal = endFrame || (nextOffset == window.End.Offset && window.End.Input == 0 && window.End.Step == 0);
                    if (!terminal)
                    {
                        position = new JournalPlaybackPosition { Offset = nextOffset };
                        Prefetch();
                    }
                }
                if (terminal)
                {
                    entries.Add(new JournalPlaybackBoundary(window.EndClock));
                    if (recordsSteps)
                        inputPositions.Add(steps.Length);
                    Finished = true;
                }
                positions = inputPositions.ToImmutable();
            }

            internal void AbandonRead()
            {
                if (PendingRead != null)
                    _ = PendingRead.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}