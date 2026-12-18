using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamFiringInput : JournalInput
    {
        public SteamFiringRequest Request { get; init; }

        public JournalSteamFiringInput(double clockTime) : base(clockTime)
        {
        }

        public override bool PayloadValid() => Request?.PayloadValid() == true;
    }
}