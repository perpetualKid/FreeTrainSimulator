using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamGearInput : JournalInput
    {
        public SteamGearPosition? Position { get; init; }

        public JournalSteamGearInput(double clockTime) : base(clockTime)
        {
        }

        public override bool PayloadValid() => SteamGearRequest.PositionValid(Position);
    }
}