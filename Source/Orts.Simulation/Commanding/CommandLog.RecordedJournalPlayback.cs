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
        public double ReplayRemainingSeconds => !ReplayActive ? 0 : Math.Max(0, ReplayEndPosition - ReplayPosition);
        public bool ReplayEndRouteClockKnown => !cutoffEnabled || recordedJournalPlayback?.UsesJournalTime != true;

        private double ReplayPosition => recordedJournalPlayback?.JournalTime ?? Simulator.ClockTime;
        private double ReplayEndPosition => recordedJournalPlayback?.EndJournalTime ?? ReplayEndsAt;

        private ReplayUpdateResult UpdateRecordedJournal(double elapsedClockSeconds, ReplayWaitMode waitMode, Action<double> nativeStep, double initialGameTime)
        {
            RecordedJournalPlayback playback = recordedJournalPlayback;
            if (!Simulator.GamePaused)
                playback.AcceptTime(elapsedClockSeconds, ReplayEndPosition);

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
                double beforePosition = ReplayPosition;
                bool clipped = cutoffEnabled && beforePosition + duration > cutoffClock;
                if (clipped)
                    duration = cutoffClock - beforePosition;
                double expectedClock = beforeClock + duration;
                double expectedPosition = clipped && playback.UsesJournalTime ? cutoffClock : beforePosition + duration;
                if (expectedPosition > playback.RequestedClock)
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
                    // The draw tests the incoming distance, which clipping this update does not change.
                    slipperyTrackReplayMode = playback.CapturesSlipperyTrackDraws
                        ? SlipperyTrackReplayMode.Captured
                        : SlipperyTrackReplayMode.Legacy;
                    nativeStep(duration);
                    if (slipperyTrackReplayMode == SlipperyTrackReplayMode.Captured && slipperyTrackDrawIndex != stagedSlipperyTrackDraws.Count)
                        throw new InvalidDataException(FormattableString.Invariant($"Native update at clock {beforeClock:R} left an unconsumed slippery-track draw (remaining spot distance {Simulator.PlayerLocomotive.Train.SlipperySpotDistanceM:R} m)."));
                    _ = journalPlayback.ResolveController(Simulator);
                    if (!double.IsFinite(expectedGameTime) || Simulator.ClockTime != expectedClock || Simulator.GameTime != expectedGameTime)
                        throw new InvalidDataException("Native update did not reach its recorded journal boundary.");
                    playback.AdvanceStep(expectedPosition);
                    JournalPlaybackProgress++;
                    failed = false;
                }
                finally
                {
                    ClearStagedSlipperyTrackDraws();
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
            internal double? JournalTime { get; private set; }
            internal double? EndJournalTime { get; }
            internal bool UsesJournalTime => JournalTime.HasValue;
            internal bool CapturesSlipperyTrackDraws { get; private set; }
            internal bool HasNextStep => stepIndex < steps.Length;
            internal double NextStep => steps[stepIndex];
            internal bool InputDue => inputIndex < inputPositions.Length && inputPositions[inputIndex] == stepIndex;

            internal RecordedJournalPlayback(ImmutableArray<double> steps, ImmutableArray<int> inputPositions, double clock, double? journalTime, double? endJournalTime)
            {
                SetChunk(steps, inputPositions, false);
                JournalTime = journalTime;
                EndJournalTime = endJournalTime;
                RequestedClock = journalTime ?? clock;
            }

            internal void SetChunk(ImmutableArray<double> steps, ImmutableArray<int> inputPositions, bool capturesSlipperyTrackDraws)
            {
                this.steps = steps;
                this.inputPositions = inputPositions;
                CapturesSlipperyTrackDraws = capturesSlipperyTrackDraws;
                stepIndex = 0;
                inputIndex = 0;
            }

            internal void AcceptTime(double seconds, double horizon) => RequestedClock = Math.Min(horizon, RequestedClock + seconds);
            internal void AdvanceStep(double position)
            {
                if (UsesJournalTime)
                    JournalTime = position;
                stepIndex++;
            }
            internal void AdvanceInput() => inputIndex++;
        }
    }
}