using System.Runtime.InteropServices;

using FreeTrainSimulator.Common;

namespace FreeTrainSimulator.Models.SaveState
{
    // MemoryPack persists these unmanaged values in declaration order.
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct TrackCircuitPinSaveState
    {
        /// <summary>Index of the linked circuit section, or -1 for an inactive pin.</summary>
        public int Link { get; init; }

        /// <summary>Direction at the linked section, which may be retained when the link is cleared.</summary>
        public TrackDirection Direction { get; init; }
    }
}