using System;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamFiremanInput : JournalInput
    {
        public SteamFiremanAction Action { get; init; }

        public JournalSteamFiremanInput(double clockTime) : base(clockTime)
        {
        }

        internal bool IsValid() => Action != SteamFiremanAction.None && Enum.IsDefined(Action);
    }
}