using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class VigilanceButtonInput : JournalInput
    {
        public VigilanceButtonInput(double clockTime) : base(clockTime) { }

        public required VigilanceButton Button { get; init; }
        public required bool Pressed { get; init; }

        public override bool PayloadValid() => true;
    }
}