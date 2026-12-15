using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamGearInput : JournalInput
    {
        public SteamGearPosition? Position { get; init; }

        public JournalSteamGearInput(double clockTime) : base(clockTime)
        {
        }
    }
}