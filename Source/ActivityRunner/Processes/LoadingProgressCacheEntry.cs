using System;
using System.Collections.Immutable;

using MemoryPack;

namespace Orts.ActivityRunner.Processes
{
    [MemoryPackable]
    internal sealed partial record LoadingProgressCacheEntry
    {
        public string DataKey { get; init; }
        public TimeSpan LoadingDuration { get; init; }
        public ImmutableArray<long> Samples { get; init; }
    }
}
