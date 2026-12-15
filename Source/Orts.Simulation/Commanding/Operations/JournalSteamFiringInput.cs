using System;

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

        internal bool IsValid() => Request?.Enabled != null && Request.Control != SteamFiringControl.None && Enum.IsDefined(Request.Control);
    }
}