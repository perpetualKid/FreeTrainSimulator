using MemoryPack;

namespace Orts.Simulation.Commanding.Logging
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReplayFileHeader
    {
        /// <summary>Gets the earliest application version allowed to read this replay.</summary>
        public string Version { get; init; }

        /// <summary>Gets the frame count, negated when camera history was omitted.</summary>
        public int EntryCount { get; init; }

        public ReplayFileHeader(string version, int entryCount)
        {
            Version = version;
            EntryCount = entryCount;
        }
    }
}