using System;

using Orts.Simulation.Commanding.Logging;

namespace Orts.Simulation.Commanding.Operations
{
    internal abstract class ReplayJournalInput : IReplayJournalInput
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }

        protected ReplayJournalInput(double clockTime)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));

            ClockTime = clockTime;
        }
    }
}