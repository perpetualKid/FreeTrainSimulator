using System;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial record ActivityAcknowledgementInput : IJournalInput
    {
        public required double ClockTime { get; init; }
        public required ActivityAcknowledgementRequest Request { get; init; }

        public bool PayloadValid() => double.IsFinite(ClockTime) && Request?.PayloadValid() == true;
    }
}