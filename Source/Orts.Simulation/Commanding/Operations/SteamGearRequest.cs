using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamGearRequest
    {
        public required SteamGearPosition? Position { get; init; }

        internal bool PayloadValid() => PositionValid(Position);

        internal static bool PositionValid(SteamGearPosition? position) => position.HasValue && Enum.IsDefined(position.Value);
    }
}