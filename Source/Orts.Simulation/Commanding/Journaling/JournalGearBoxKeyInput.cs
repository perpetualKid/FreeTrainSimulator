using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalGearBoxKeyInput : JournalInput
    {
        public bool Increase { get; init; }
        public bool Pressed { get; init; }

        public JournalGearBoxKeyInput(double clockTime) : base(clockTime)
        {
        }
    }
}