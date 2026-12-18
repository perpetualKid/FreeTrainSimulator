using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamFiringRequest
    {
        public required SteamFiringControl Control { get; init; }
        public required bool? Enabled { get; init; }

        internal bool PayloadValid() => Enabled.HasValue && Control != SteamFiringControl.None && Enum.IsDefined(Control);
    }
}
