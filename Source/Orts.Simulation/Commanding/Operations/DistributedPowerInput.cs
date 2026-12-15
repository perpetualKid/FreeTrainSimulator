using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record DistributedPowerInput : IJournalInput
    {
        /// <summary>The native input boundary in simulation clock seconds.</summary>
        public required double ClockTime { get; init; }

        /// <summary>The requested action and pre-action consist identity.</summary>
        public required DistributedPowerRequest Request { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Request?.PayloadValid() == true && Request.Action != DistributedPowerAction.DynamicBrake;
    }
}