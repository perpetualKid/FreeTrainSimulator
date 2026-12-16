using System;
using System.Collections.Immutable;
using System.IO;

using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private RecordedJournalPlayback recordedJournalPlayback;

        internal bool HasRecordedJournalCadence => recordedJournalPlayback != null;

        private ReplayUpdateResult UpdateRecordedJournal(double elapsedClockSeconds, ReplayWaitMode waitMode, Action<double> nativeStep, double initialGameTime)
        {
            RecordedJournalPlayback playback = recordedJournalPlayback;
            if (!Simulator.GamePaused)
                playback.AcceptTime(elapsedClockSeconds, ReplayEndsAt);

            int commandsRemaining = commandBudget;
            int stepsRemaining = nativeStepBudget;
            int framesRemaining = journalFrameBudget;
            while (DispatchDueCommands(waitMode, ref commandsRemaining))
            {
                if (replayCommands.Count == 0 && !playback.HasNextStep)
                {
                    if (journalWindowReader != null && !journalWindowReader.Finished)
                    {
                        if (!TryLoadJournalChunk(ref framesRemaining))
                            break;
                        continue;
                    }
                    CompleteReplay();
                    break;
                }

                if (Simulator.GamePaused && !(Simulator.ActivityRun?.PendingEvent == true && playback.HasNextStep && playback.NextStep == 0))
                {
                    Status = ReplayPlaybackState.Blocked;
                    break;
                }

                if (!playback.HasNextStep)
                {
                    failed = true;
                    Status = ReplayPlaybackState.Failed;
                    throw new InvalidDataException("Recorded journal cadence ended before its playback boundary.");
                }

                double duration = playback.NextStep;
                double beforeClock = Simulator.ClockTime;
                if (cutoffEnabled && beforeClock + duration > cutoffClock)
                    duration = cutoffClock - beforeClock;
                double expectedClock = beforeClock + duration;
                if (expectedClock > playback.RequestedClock)
                    break;
                if (stepsRemaining-- == 0)
                {
                    workBudgetPending = true;
                    break;
                }

                double expectedGameTime = Simulator.GameTime + duration;
                failed = true;
                Status = ReplayPlaybackState.Failed;
                executingReplay = true;
                try
                {
                    nativeStep(duration);
                    _ = journalPlayback.ResolveController(Simulator);
                    if (!double.IsFinite(expectedGameTime) || Simulator.ClockTime != expectedClock || Simulator.GameTime != expectedGameTime)
                        throw new InvalidDataException("Native update did not reach its recorded journal boundary.");
                    playback.AdvanceStep();
                    JournalPlaybackProgress++;
                    failed = false;
                }
                finally
                {
                    executingReplay = false;
                }
            }
            return Result(initialGameTime);
        }

        private sealed class RecordedJournalPlayback
        {
            private ImmutableArray<double> steps;
            private ImmutableArray<int> inputPositions;
            private int stepIndex;
            private int inputIndex;

            internal double RequestedClock { get; private set; }
            internal bool HasNextStep => stepIndex < steps.Length;
            internal double NextStep => steps[stepIndex];
            internal bool InputDue => inputIndex < inputPositions.Length && inputPositions[inputIndex] == stepIndex;

            internal RecordedJournalPlayback(ImmutableArray<double> steps, ImmutableArray<int> inputPositions, double clock)
            {
                SetChunk(steps, inputPositions);
                RequestedClock = clock;
            }

            internal void SetChunk(ImmutableArray<double> steps, ImmutableArray<int> inputPositions)
            {
                this.steps = steps;
                this.inputPositions = inputPositions;
                stepIndex = 0;
                inputIndex = 0;
            }

            internal void AcceptTime(double seconds, double horizon) => RequestedClock = Math.Min(horizon, RequestedClock + seconds);
            internal void AdvanceStep() => stepIndex++;
            internal void AdvanceInput() => inputIndex++;
        }
    }
}