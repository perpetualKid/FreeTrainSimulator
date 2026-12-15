using System;

namespace Orts.Simulation.Commanding.Journaling
{
    internal abstract class JournalInput : IJournalInput
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }

        protected JournalInput(double clockTime)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));

            ClockTime = clockTime;
        }

        public abstract bool PayloadValid();
    }
}