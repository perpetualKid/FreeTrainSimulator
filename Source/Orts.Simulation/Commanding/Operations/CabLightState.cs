using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Requested cab light switch state.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class CabLightState
    {
        /// <summary>Gets whether the cab light should be on.</summary>
        public bool Enabled { get; init; }
    }
}