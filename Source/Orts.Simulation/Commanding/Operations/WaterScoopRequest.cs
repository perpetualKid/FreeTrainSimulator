using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A request to raise or lower the player's water scoop.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class WaterScoopRequest
    {
        /// <summary>Gets whether the scoop was requested down; null denotes a missing wire value.</summary>
        public required bool? Lowered { get; init; }

        internal bool PayloadValid() => Lowered.HasValue;
    }
}