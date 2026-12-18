using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A request to set sanding on the player train.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class SanderRequest
    {
        /// <summary>Gets the requested state; null denotes a missing wire value.</summary>
        public required bool? Enabled { get; init; }

        internal bool PayloadValid() => Enabled.HasValue;
    }
}