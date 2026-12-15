using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamFiremanRequest
    {
        public required SteamFiremanAction Action { get; init; }

        internal bool PayloadValid() => ActionValid(Action);

        internal static bool ActionValid(SteamFiremanAction action) => action != SteamFiremanAction.None && Enum.IsDefined(action);
    }
}