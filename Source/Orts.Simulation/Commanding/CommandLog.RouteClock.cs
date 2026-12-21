using System;
using System.IO;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public void ShiftRouteClock(double seconds, Action beforeApply)
        {
            ArgumentNullException.ThrowIfNull(beforeApply);
            if (seconds == 0)
                return;
            if (!double.IsFinite(seconds))
                throw new ArgumentOutOfRangeException(nameof(seconds));

            beforeApply();
            double clock = Simulator.ClockTime;
            double afterClock = clock + seconds;
            if (afterClock == clock)
                return;

            ObservePeriodicJournalInputBoundary();
            RouteClockShiftInput input = new RouteClockShiftInput(clock) { AfterClock = afterClock };
            if (periodicJournalTime.HasValue && PeriodicCommandJournalAcceptingInputs && input.PayloadValid())
            {
                MarkManualHistoryIncomplete();
                brakeJournalRecording?.Invalidate("Route clock shifted outside the brake-only journal timeline.");
                RecordPeriodicJournalInput(input);
            }
            else
            {
                MarkReplayHistoryUnavailable(nameof(ShiftRouteClock));
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.ClockDiscontinuity, nameof(ShiftRouteClock));
            }

            Simulator.ClockTime = afterClock;
            if (PeriodicCommandJournalAcceptingInputs)
                periodicCommandClock = afterClock;
        }

        private void ApplyJournalRouteClockShift(RouteClockShiftInput input)
        {
            if (recordedJournalPlayback?.UsesJournalTime != true || !input.PayloadValid() || Simulator.ClockTime != input.ClockTime)
                throw new InvalidDataException("Route clock shift does not match its recorded boundary.");
            Simulator.ClockTime = input.AfterClock;
        }
    }
}
