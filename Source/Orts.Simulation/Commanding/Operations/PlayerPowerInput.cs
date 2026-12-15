using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class PlayerPowerInput : JournalInput
    {
        public PlayerPowerInput(double clockTime) : base(clockTime) { }

        public required PlayerPowerAction Action { get; init; }

        public override bool PayloadValid() => true;
    }
}