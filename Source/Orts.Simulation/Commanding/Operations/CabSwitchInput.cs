using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class CabSwitchInput : JournalInput
    {
        public CabSwitchInput(double clockTime) : base(clockTime) { }

        public required CabSwitchAction Action { get; init; }

        public override bool PayloadValid() => true;
    }
}