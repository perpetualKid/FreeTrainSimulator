using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalSteamFiringRateInput : IJournalInput
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public double ClockTime { get; }
        public SteamHandleRequest Request { get; init; }

        public JournalSteamFiringRateInput(double clockTime)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));

            ClockTime = clockTime;
        }

        public bool PayloadValid() => Request?.Control == SteamHandleControl.FiringRate && Request.PayloadValid();
    }
}