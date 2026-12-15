using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A request to set the manual bell, independent of horn-triggered ringing.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ManualBellRequest
    {
        /// <summary>Gets whether the manual bell was requested on; null denotes a missing wire value.</summary>
        public required bool? Enabled { get; init; }

        internal bool PayloadValid() => Enabled.HasValue;
    }
}