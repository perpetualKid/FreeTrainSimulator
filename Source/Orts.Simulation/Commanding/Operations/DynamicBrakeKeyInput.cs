using MemoryPack;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class DynamicBrakeKeyInput : JournalInput
    {
        /// <summary>Gets whether the edge belongs to the increase key.</summary>
        public bool Increase { get; }

        /// <summary>Gets whether the key was pressed rather than released.</summary>
        public bool Pressed { get; }

        public override bool PayloadValid() => true;

        public DynamicBrakeKeyInput(double clockTime, bool increase, bool pressed) : base(clockTime)
        {
            Increase = increase;
            Pressed = pressed;
        }
    }
}