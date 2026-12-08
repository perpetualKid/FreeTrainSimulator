using MemoryPack;

namespace FreeTrainSimulator.Toolbox.Settings
{
    [MemoryPackable]
    public sealed partial record LocationToolSettings
    {
        /// <summary>Whether the location tool displays world coordinates.</summary>
        public required bool UseWorldCoordinates { get; init; }
    }
}
