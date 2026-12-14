using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class CabChangeInput : JournalInput
    {
        public CabChangeInput(double clockTime) : base(clockTime) { }

        public required CabChangeRequest Request { get; init; }
    }
}