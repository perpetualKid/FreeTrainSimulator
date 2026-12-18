using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record SafetyControlRequest
    {
        /// <summary>Gets the player locomotive control receiving the input.</summary>
        public required SafetyControl Control { get; init; }

        /// <summary>Gets the requested state; null denotes a missing wire value.</summary>
        public required bool? Pressed { get; init; }

        internal bool PayloadValid() => Control is SafetyControl.Alerter or SafetyControl.EmergencyPushButton && Pressed.HasValue;
    }
}