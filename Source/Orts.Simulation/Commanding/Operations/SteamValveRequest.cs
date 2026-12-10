using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamValveRequest
    {
        public required SteamValve Valve { get; init; }
        public required bool? Open { get; init; }
    }
}