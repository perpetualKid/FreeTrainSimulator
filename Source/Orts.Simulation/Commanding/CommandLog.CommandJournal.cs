using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Orts.Simulation.Multiplayer;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        private PeriodicCommandJournal periodicCommandJournal;
        private Func<bool> commandJournalTargetsMatch;
        private double periodicCommandClock;
        private double? periodicNativeClock;

        private CommandJournalStopReason? CommandJournalFailure => periodicCommandJournal?.Failure;

        private bool PeriodicCommandJournalActive => periodicCommandJournal != null && !periodicCommandJournal.Stopped;
        private bool PeriodicCommandJournalAcceptingInputs => PeriodicCommandJournalActive && !CommandJournalFailure.HasValue;

        /// <summary>Starts command journal recording while the simulation is idle.</summary>
        /// <remarks>Serialize recording lifecycle calls and await startup before handing the simulator to the updater.</remarks>
        public async Task<CommandJournalRecording> StartCommandJournalRecordingAsync(string journalPath, Guid sessionId, Guid baselineId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (Action confirmBaseline, Func<bool> targetsMatch) = PrepareCommandJournalCapture();
            double clock = Simulator.ClockTime;
            FileStream stream = null;
            try
            {
                stream = new FileStream(journalPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous);
                PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, baselineId, clock, TimeProvider.System, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (clock != Simulator.ClockTime)
                    throw new InvalidOperationException("The simulation moved while the command journal baseline was being initialized.");
                confirmBaseline();
                CommandJournalRecording recording = new CommandJournalRecording(journal, () => StopCommandJournalRecordingAsync(journal));
                commandJournalTargetsMatch = targetsMatch;
                periodicCommandClock = clock;
                periodicCommandJournal = journal;
                stream = null;
                return recording;
            }
            finally
            {
                if (stream != null)
                    await stream.DisposeAsync().ConfigureAwait(false);
            }
        }

        private Task<CommandJournalStopResult> StopCommandJournalRecordingAsync(PeriodicCommandJournal journal)
        {
            ObservePeriodicCommandBoundary(periodicCommandClock);
            return journal.StopAsync(periodicCommandClock);
        }

        private void ObservePeriodicCommandBoundary(double expectedClock)
        {
            if (!PeriodicCommandJournalAcceptingInputs)
                return;
            if (MultiPlayerManager.IsMultiPlayer() || Simulator.TimetableMode || Simulator.ActivityRun != null)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
            else if (!commandJournalTargetsMatch())
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.TargetChanged);
            else if (!double.IsFinite(Simulator.ClockTime) || Simulator.ClockTime != expectedClock)
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.ClockDiscontinuity);
        }

        internal void InvalidatePeriodicCommandJournal(CommandJournalStopReason reason) => periodicCommandJournal?.Invalidate(reason);

        private void ObservePeriodicJournalInputBoundary() => ObservePeriodicCommandBoundary(periodicNativeClock ?? periodicCommandClock);

        private void RecordPeriodicJournalInput(IReplayJournalInput input) => periodicCommandJournal.Record(input);

        private void AdvancePeriodicJournalStep(double elapsedClockSeconds, double expectedClock, Action<double> nativeStep)
        {
            if (!PeriodicCommandJournalActive)
            {
                nativeStep(elapsedClockSeconds);
                return;
            }

            periodicNativeClock = expectedClock;
            try
            {
                nativeStep(elapsedClockSeconds);
            }
            catch
            {
                InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedSimulationState);
                throw;
            }
            finally
            {
                periodicNativeClock = null;
            }
        }

        private void CommitPeriodicJournalBoundary(double expectedClock)
        {
            ObservePeriodicCommandBoundary(expectedClock);
            if (periodicCommandJournal != null && !CommandJournalFailure.HasValue)
                periodicCommandClock = expectedClock;
            periodicCommandJournal?.CommitAtBoundary(periodicCommandClock);
        }
    }
}