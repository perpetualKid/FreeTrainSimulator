using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ThrottleKeyInput : JournalInput
    {
        /// <summary>Gets whether this is the increase key.</summary>
        public bool Increase { get; }

        /// <summary>Gets whether this is a press rather than a release.</summary>
        public bool Pressed { get; }

        public override bool PayloadValid() => true;

        public ThrottleKeyInput(double clockTime, bool increase, bool pressed) : base(clockTime)
        {
            Increase = increase;
            Pressed = pressed;
        }
    }
}