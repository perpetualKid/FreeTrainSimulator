using System;

using MemoryPack;

using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamHandleRequest
    {
        public required SteamHandleControl Control { get; init; }
        public required SteamHandleAction Action { get; init; }
        public required float? Value { get; init; }

        internal bool PayloadValid() => Control != SteamHandleControl.None && Enum.IsDefined(Control)
            && (!Value.HasValue || float.IsFinite(Value.Value))
            && Action switch
            {
                SteamHandleAction.Increase or SteamHandleAction.Decrease => true,
                SteamHandleAction.Stop => !Value.HasValue,
                SteamHandleAction.SetValue => Value.HasValue && Control != SteamHandleControl.FiringRate,
                SteamHandleAction.SetPercent => Value is >= -100f and <= 100f && Control == SteamHandleControl.Cutoff,
                _ => false,
            };
    }
}