using MemoryPack;

namespace FreeTrainSimulator.Toolbox.Settings
{
    /// <summary>
    /// Platform-neutral, durable placement of the toolbox shell window: the restored (normal) rectangle plus
    /// whether the window was maximized. <see cref="WindowBoundsManager"/> converts this to and from the Win32
    /// placement structure at the interop boundary, keeping native types out of the persisted settings schema.
    /// </summary>
    [MemoryPackable]
    public sealed partial record WindowPlacementSettings
    {
        /// <summary>Left edge of the restored window rectangle.</summary>
        public required int Left { get; init; }

        /// <summary>Top edge of the restored window rectangle.</summary>
        public required int Top { get; init; }

        /// <summary>Right edge of the restored window rectangle.</summary>
        public required int Right { get; init; }

        /// <summary>Bottom edge of the restored window rectangle.</summary>
        public required int Bottom { get; init; }

        /// <summary>Whether to reopen the window maximized.</summary>
        public required bool Maximized { get; init; }
    }
}
