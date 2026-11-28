using MemoryPack;

namespace FreeTrainSimulator.Online.Operations
{
    /// <summary>
    /// Passive wiper-state payload shared by simulation operation adapters, not the current multiplayer wire format.
    /// </summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class WiperState
    {
        /// <summary>
        /// Gets the requested wiper state. This first serialized member must retain its order and type.
        /// </summary>
        public bool Enabled { get; init; }

        /// <summary>
        /// Creates a requested wiper state without applying any simulation operation.
        /// </summary>
        /// <param name="enabled">Whether the wipers should be on.</param>
        public WiperState(bool enabled)
        {
            Enabled = enabled;
        }
    }
}