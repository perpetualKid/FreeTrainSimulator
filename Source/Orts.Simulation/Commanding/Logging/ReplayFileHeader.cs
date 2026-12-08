using MemoryPack;

namespace Orts.Simulation.Commanding.Logging
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReplayFileHeader
    {
        /// <summary>Gets the earliest application version allowed to read this replay.</summary>
        public string Version { get; init; }

        /// <summary>Gets the number of replay frames following the header.</summary>
        public int EntryCount { get; init; }

        public ReplayFileHeader(string version, int entryCount)
        {
            Version = version;
            EntryCount = entryCount;
        }
    }
}