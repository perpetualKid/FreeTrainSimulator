using MemoryPack;

namespace FreeTrainSimulator.Toolbox.Settings
{
    [MemoryPackable]
    public sealed partial record ToolWindowSettingsStore
    {
        [MemoryPackConstructor]
        public ToolWindowSettingsStore(LocationToolSettings locationToolSettings, DebugOverlaySettings debugOverlaySettings)
        {
            LocationToolSettings = locationToolSettings ?? new LocationToolSettings { UseWorldCoordinates = true };
            DebugOverlaySettings = debugOverlaySettings ?? new DebugOverlaySettings { CurrentPanel = null };
        }

        public ToolWindowSettingsStore()
            : this(new LocationToolSettings { UseWorldCoordinates = true }, new DebugOverlaySettings { CurrentPanel = null })
        {
        }

        public LocationToolSettings LocationToolSettings { get; init; } = new LocationToolSettings { UseWorldCoordinates = true };

        public DebugOverlaySettings DebugOverlaySettings { get; init; } = new DebugOverlaySettings { CurrentPanel = null };
    }
}
