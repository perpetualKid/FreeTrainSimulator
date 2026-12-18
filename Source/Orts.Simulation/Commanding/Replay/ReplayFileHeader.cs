using MemoryPack;

namespace Orts.Simulation.Commanding.Replay
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record ReplayFileHeader
    {
        /// <summary>Gets the earliest application version allowed to read this replay.</summary>
        public required string Version { get; init; }

        /// <summary>Gets the frame count, negated when camera history was omitted.</summary>
        public required int EntryCount { get; init; }
    }
}