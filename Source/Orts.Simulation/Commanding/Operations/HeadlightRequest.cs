using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A headlight input, resolved against the headlight and master-key state at application time.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class HeadlightRequest
    {
        /// <summary>Gets the requested headlight action.</summary>
        public required HeadlightAction Action { get; init; }

        internal bool PayloadValid() => Action != HeadlightAction.None && Enum.IsDefined(Action);
    }
}