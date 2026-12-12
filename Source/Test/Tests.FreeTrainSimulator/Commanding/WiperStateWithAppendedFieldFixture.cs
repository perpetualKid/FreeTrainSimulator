using MemoryPack;

namespace Tests.FreeTrainSimulator.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class WiperStateWithAppendedFieldFixture
    {
        /// <summary>Gets the unchanged first serialized boolean.</summary>
        public bool Enabled { get; init; }

        /// <summary>Gets a synthetic appended member used to exercise version tolerance.</summary>
        public int Marker { get; init; }

        public WiperStateWithAppendedFieldFixture(bool enabled, int marker)
        {
            Enabled = enabled;
            Marker = marker;
        }
    }
}