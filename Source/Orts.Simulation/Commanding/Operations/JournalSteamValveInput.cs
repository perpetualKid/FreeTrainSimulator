using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamValveInput : JournalInput
    {
        public SteamValveRequest Request { get; init; }

        public JournalSteamValveInput(double clockTime) : base(clockTime)
        {
        }

        public override bool PayloadValid() => Request?.PayloadValid() == true;
    }
}