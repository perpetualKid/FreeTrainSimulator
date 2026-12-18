using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class VigilanceResetInput : JournalInput
    {
        public VigilanceResetInput(double clockTime) : base(clockTime) { }

        public override bool PayloadValid() => true;
    }
}