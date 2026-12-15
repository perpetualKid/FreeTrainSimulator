using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>An odometer reset button input. Only pressing resets the distance reference.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class OdometerResetRequest
    {
        /// <summary>Gets the requested button edge.</summary>
        public required OdometerResetEdge Edge { get; init; }

        internal bool PayloadValid() => Edge != OdometerResetEdge.None && Enum.IsDefined(Edge);
    }
}