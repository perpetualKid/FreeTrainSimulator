using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class JournalSteamFiremanInput : JournalInput
    {
        public SteamFiremanAction Action { get; init; }

        public JournalSteamFiremanInput(double clockTime) : base(clockTime)
        {
        }

        public override bool PayloadValid() => SteamFiremanRequest.ActionValid(Action);
    }
}