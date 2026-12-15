using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ImmediateRefillInput : JournalInput
    {
        public ImmediateRefillInput(double clockTime) : base(clockTime) { }

        public required RefillRequest Request { get; init; }

        public override bool PayloadValid() => Request?.PayloadValid() == true && !Request.Pressed.HasValue;
    }
}