using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record SteamFiremanRequest
    {
        public required SteamFiremanAction Action { get; init; }
    }
}