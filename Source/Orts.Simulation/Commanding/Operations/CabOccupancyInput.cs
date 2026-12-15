using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class CabOccupancyInput : JournalInput
    {
        public CabOccupancyInput(double clockTime) : base(clockTime) { }

        public required bool InsideCab { get; init; }

        public override bool PayloadValid() => true;
    }
}