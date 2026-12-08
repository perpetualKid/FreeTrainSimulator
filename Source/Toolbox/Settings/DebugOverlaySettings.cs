using MemoryPack;

namespace FreeTrainSimulator.Toolbox.Settings
{
    [MemoryPackable]
    public sealed partial record DebugOverlaySettings
    {
        /// <summary>The last selected debug panel, or null if none was saved.</summary>
        public required string CurrentPanel { get; init; }
    }
}
