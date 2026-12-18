using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JunctionSwitchInput : JournalInput
    {
        public JunctionSwitchInput(double clockTime) : base(clockTime) { }

        public required JunctionSwitchRequest Request { get; init; }

        public override bool PayloadValid() => true;
    }
}