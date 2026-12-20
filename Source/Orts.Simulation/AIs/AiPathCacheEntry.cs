using System.Collections.Immutable;

using MemoryPack;

namespace Orts.Simulation.AIs
{
    [MemoryPackable]
    internal sealed partial record AiPathCacheEntry
    {
        public string InputFingerprint { get; init; }
        public ImmutableArray<AiPathCacheNode> Nodes { get; init; }
    }
}