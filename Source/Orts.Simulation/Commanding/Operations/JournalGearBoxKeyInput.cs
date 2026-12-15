using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalGearBoxKeyInput : JournalInput
    {
        public bool Increase { get; init; }
        public bool Pressed { get; init; }

        public override bool PayloadValid() => true;

        public JournalGearBoxKeyInput(double clockTime) : base(clockTime)
        {
        }
    }
}