using System.Runtime.InteropServices;

namespace FreeTrainSimulator.Models.SaveState
{
    // MemoryPack persists these unmanaged values in declaration order.
    [StructLayout(LayoutKind.Sequential)]
    public readonly record struct TimetableStartDelaySaveState
    {
        /// <summary>Fixed component of the timetable start delay, in seconds.</summary>
        public int FixedPart { get; init; }

        /// <summary>Range for the random component of the delay, in seconds.</summary>
        public int RandomPart { get; init; }
    }
}