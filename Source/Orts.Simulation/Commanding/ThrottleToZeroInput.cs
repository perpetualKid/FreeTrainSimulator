using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ThrottleToZeroInput : ReplayJournalInput
    {
        public ThrottleToZeroInput(double clockTime) : base(clockTime)
        {
        }
    }
}
