using MemoryPack;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamInjectorFlowInput : JournalInput
    {
        public SteamHandleRequest Request { get; init; }

        public JournalSteamInjectorFlowInput(double clockTime) : base(clockTime)
        {
        }

        public override bool PayloadValid() => Request?.Control is SteamHandleControl.Injector1 or SteamHandleControl.Injector2
            && Request.PayloadValid();
    }
}