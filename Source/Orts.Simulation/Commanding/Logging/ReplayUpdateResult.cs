namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>The actual native advancement and retained scheduler work from one update.</summary>
    public readonly record struct ReplayUpdateResult
    {
        /// <summary>The actual increase in Simulator.GameTime, including terminal debt drainage.</summary>
        public double ConsumedClockSeconds { get; init; }

        /// <summary>Previously accepted elapsed time still owned by the scheduler; do not resubmit it.</summary>
        public double PendingClockSeconds { get; init; }

        /// <summary>The scheduler state after the update.</summary>
        public ReplayPlaybackState Status { get; init; }

        /// <summary>Whether bounded command or native-step work requires another update, even with zero pending time.</summary>
        public bool WorkBudgetPending { get; init; }

        public ReplayUpdateResult(double consumedClockSeconds, double pendingClockSeconds, ReplayPlaybackState status, bool workBudgetPending)
        {
            ConsumedClockSeconds = consumedClockSeconds;
            PendingClockSeconds = pendingClockSeconds;
            Status = status;
            WorkBudgetPending = workBudgetPending;
        }
    }
}