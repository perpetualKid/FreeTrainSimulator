using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class BrakeButtonInput : JournalInput
    {
        public BrakeButtonInput(double clockTime) : base(clockTime) { }

        public required CabButton Button { get; init; }
        public required bool Pressed { get; init; }

        public override bool PayloadValid() => true;
    }
}