using FreeTrainSimulator.Common;

using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReverserPositionInput : JournalInput
    {
        public ReverserPositionInput(double clockTime) : base(clockTime) { }

        public required MidpointDirection Direction { get; init; }
    }
}