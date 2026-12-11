using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record BrakeButtonRequest
    {
        public required BrakeButton Button { get; init; }

        /// <summary>Gets the requested button state; null denotes a missing wire value.</summary>
        public required bool? Pressed { get; init; }

        internal bool IsValid() => Enum.IsDefined(Button) && Pressed.HasValue;
    }
}