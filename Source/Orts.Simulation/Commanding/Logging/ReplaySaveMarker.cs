using System;
using System.IO;

using MemoryPack;

namespace Orts.Simulation.Commanding.Logging
{
    /// <summary>Identifies a saved snapshot without executing or recording a simulation command.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ReplaySaveMarker : IReplayEntry
    {
        /// <summary>Gets the snapshot clock.</summary>
        public double ClockTime { get; }

        /// <summary>Gets the snapshot filename without its extension or directory.</summary>
        public string FileStem { get; }

        /// <summary>Gets whether traction state was incomplete, or null when the writer did not check.</summary>
        public bool? TractionSwitchCheckpointIncomplete { get; init; }

        public ReplaySaveMarker(double clockTime, string fileStem)
        {
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));

            ArgumentException.ThrowIfNullOrWhiteSpace(fileStem);

            if (fileStem.Length > 255 || fileStem.EndsWith('.') || fileStem.EndsWith(' ') || fileStem.AsSpan().ContainsAny("\\/:") || fileStem.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("A replay save marker requires a local filename stem.", nameof(fileStem));

            ClockTime = clockTime;
            FileStem = fileStem;
        }
    }
}