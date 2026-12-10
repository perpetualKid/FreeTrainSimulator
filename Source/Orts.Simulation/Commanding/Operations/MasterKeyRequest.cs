using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Requested master-key switch position, not the resulting power state.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class MasterKeyRequest
    {
        /// <summary>Gets whether the key is requested on.</summary>
        public bool Enabled { get; init; }
    }
}