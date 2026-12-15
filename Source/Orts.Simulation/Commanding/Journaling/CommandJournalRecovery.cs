using System;
using System.Threading;
using System.Threading.Tasks;

using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding.Journaling
{
    public static class CommandJournalRecovery
    {
        public const double StepSeconds = 0.125;
        public const double DefaultMarginSeconds = 10;

        internal const int MaxLegacyBatches = 1024;
        internal const int MaxLegacyInputs = 16_384;
        internal const int MaxLegacySteps = 1_048_576;

        /// <summary>Advances a staged recovery through the simulator's bounded update path, stopping at the exclusive cutoff.</summary>
        public static void AdvanceToCutoff(Simulator simulator, CancellationToken cancellationToken) => AdvanceToCutoffAsync(simulator, cancellationToken).GetAwaiter().GetResult();

        /// <summary>Advances a staged exact replay through its committed marker.</summary>
        public static void AdvanceToMarker(Simulator simulator, CancellationToken cancellationToken) => AdvanceToMarkerAsync(simulator, cancellationToken).GetAwaiter().GetResult();

        /// <summary>Advances staged recovery without blocking on the next verified batch.</summary>
        public static Task AdvanceToCutoffAsync(Simulator simulator, CancellationToken cancellationToken) => AdvanceToBoundaryAsync(simulator, ReplayPlaybackState.Cutoff, cancellationToken);

        /// <summary>Advances a staged exact replay without blocking on the next verified batch.</summary>
        public static Task AdvanceToMarkerAsync(Simulator simulator, CancellationToken cancellationToken) => AdvanceToBoundaryAsync(simulator, ReplayPlaybackState.Complete, cancellationToken);

        private static async Task AdvanceToBoundaryAsync(Simulator simulator, ReplayPlaybackState boundary, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(simulator);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                while (simulator.Log.Status != boundary)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bool draining = simulator.Log.PendingReplayWork;
                    double step = draining ? 0 : simulator.Log.HasRecordedJournalCadence
                        ? Math.BitIncrement(Math.Max(0, simulator.Log.ReplayEndsAt - simulator.ClockTime)) : StepSeconds;
                    long progress = simulator.Log.JournalPlaybackProgress;
                    ReplayUpdateResult result = simulator.Update(step, ReplayWaitMode.Accelerated);

                    if (result.Status == boundary)
                        return;

                    if (result.Status != ReplayPlaybackState.Running)
                        throw new InvalidOperationException(FormattableString.Invariant($"Replay stopped before {boundary} at clock {simulator.ClockTime:R}: {result.Status}."));

                    if (simulator.Log.HasPendingJournalPlaybackRead)
                        await simulator.Log.WaitForPendingJournalPlaybackDataAsync(cancellationToken).ConfigureAwait(false);
                    else if (result.ConsumedClockSeconds <= 0 && progress == simulator.Log.JournalPlaybackProgress)
                        throw new InvalidOperationException(FormattableString.Invariant($"Replay made no progress at clock {simulator.ClockTime:R}."));
                }
            }
            catch
            {
                simulator.Log.AbortJournalPlayback();
                throw;
            }
        }
    }
}