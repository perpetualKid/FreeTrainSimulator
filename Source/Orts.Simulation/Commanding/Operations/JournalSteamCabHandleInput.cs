using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record JournalSteamCabHandleInput : IJournalInput
    {
        /// <summary>Gets the simulation clock at which the input was applied.</summary>
        public required double ClockTime { get; init; }

        /// <summary>Gets the native steam handle operation.</summary>
        public required SteamHandleRequest Request { get; init; }

        internal static bool SupportsControl(SteamHandleControl control) =>
            control is SteamHandleControl.Cutoff or SteamHandleControl.Damper or SteamHandleControl.FireboxDoor;

        public bool PayloadValid() => double.IsFinite(ClockTime) && Request != null
            && SupportsControl(Request.Control) && Request.PayloadValid();
    }
}