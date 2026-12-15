using System;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamValveInput : JournalInput
    {
        public SteamValveRequest Request { get; init; }

        public JournalSteamValveInput(double clockTime) : base(clockTime)
        {
        }

        internal bool IsValid() => Request?.Open != null && Request.Valve != SteamValve.None && Enum.IsDefined(Request.Valve);
    }
}