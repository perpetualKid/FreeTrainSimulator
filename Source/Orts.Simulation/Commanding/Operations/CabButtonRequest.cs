using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CabButtonRequest
    {
        public required CabButton Button { get; init; }

        /// <summary>Gets the requested button state; null denotes a missing wire value.</summary>
        public required bool? Pressed { get; init; }

        internal bool PayloadValid() => Button != CabButton.None && Enum.IsDefined(Button) && Pressed.HasValue;
    }
}