using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class EngineBrakeValueInput : JournalInput
    {
        public EngineBrakeValueInput(double clockTime) : base(clockTime) { }

        public required float Value { get; init; }

        public override bool PayloadValid() => true;
    }
}