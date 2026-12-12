using System;
using System.Threading;

using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding.Journaling
{
    public static class CommandJournalRecovery
    {
        public const int MaximumUpdates = 1_000_000;
        public const double StepSeconds = 0.125;
        public const double DefaultMarginSeconds = 10;

        internal const int MaxRetainedBatches = 1024;
        internal const int MaxRetainedInputs = 16_384;

        /// <summary>Advances a staged recovery through the simulator's bounded update path, stopping at the exclusive cutoff.</summary>
        public static void AdvanceToCutoff(Simulator simulator, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(simulator);
            cancellationToken.ThrowIfCancellationRequested();
            for (int update = 0; update < MaximumUpdates && !simulator.Log.ReplayCutoff; update++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                double step = simulator.Log.PendingReplayWork ? 0 : StepSeconds;
                ReplayUpdateResult result = simulator.Update(step, ReplayWaitMode.Accelerated);
                if (result.Status == ReplayPlaybackState.Cutoff)
                    return;
                if (result.Status != ReplayPlaybackState.Running)
                    throw new InvalidOperationException(FormattableString.Invariant($"Replay stopped before cutoff at clock {simulator.ClockTime:R}: {result.Status}."));
                if (result.ConsumedClockSeconds <= 0 && !result.WorkBudgetPending)
                    throw new InvalidOperationException(FormattableString.Invariant($"Replay made no progress at clock {simulator.ClockTime:R}."));
            }

            if (!simulator.Log.ReplayCutoff)
                throw new InvalidOperationException(FormattableString.Invariant($"Replay exceeded the update limit before cutoff at clock {simulator.ClockTime:R}."));
        }
    }
}