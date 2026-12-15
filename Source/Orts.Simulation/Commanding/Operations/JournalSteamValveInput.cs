using System;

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

        internal bool IsValid() => Request?.Open != null && Request.Valve != SteamValve.None && Enum.IsDefined(Request.Valve);
    }
}