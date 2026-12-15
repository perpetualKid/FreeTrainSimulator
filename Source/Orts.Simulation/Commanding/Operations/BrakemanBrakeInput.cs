using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class BrakemanBrakeInput : JournalInput
    {
        public BrakemanBrakeInput(double clockTime) : base(clockTime) { }

        public required BrakeHandleRequest Request { get; init; }

        public override bool PayloadValid() => true;
    }
}