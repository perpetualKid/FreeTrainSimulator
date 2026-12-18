using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class PantographInput : JournalInput
    {
        public PantographInput(double clockTime) : base(clockTime) { }

        public required PantographRequest Request { get; init; }

        public override bool PayloadValid() => Request?.PayloadValid() == true;
    }
}