using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamGearRequest
    {
        public required SteamGearPosition? Position { get; init; }
    }
}