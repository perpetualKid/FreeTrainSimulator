using MemoryPack;

namespace Tests.FreeTrainSimulator.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class WiperStateBooleanOnlyFixture
    {
        /// <summary>Gets the original first serialized boolean.</summary>
        public bool Enabled { get; init; }

        public WiperStateBooleanOnlyFixture(bool enabled)
        {
            Enabled = enabled;
        }
    }
}