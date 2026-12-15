using MemoryPack;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamBlowerInput : JournalInput
    {
        public SteamHandleRequest Request { get; init; }

        public JournalSteamBlowerInput(double clockTime) : base(clockTime)
        {
        }

        internal bool IsValid() => Request?.Control == SteamHandleControl.Blower && Request.IsValid();
    }
}