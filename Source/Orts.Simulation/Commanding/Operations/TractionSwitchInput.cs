using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class TractionSwitchInput : JournalInput
    {
        public TractionSwitchInput(double clockTime) : base(clockTime) { }

        public required TractionSwitchRequest Request { get; init; }

        public override bool PayloadValid() => Request?.PayloadValid() == true && Request.Device == TractionSwitchDevice.TractionCutOffRelay;
    }
}