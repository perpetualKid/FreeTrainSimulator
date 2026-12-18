using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ThrottleReplayRequest
    {
        /// <summary>Gets the logical throttle action to apply.</summary>
        public required ThrottleReplayAction Action { get; init; }

        /// <summary>Gets the requested cab value, present only for a direct setting.</summary>
        public float? Value { get; init; }

        internal bool PayloadValid() => Action switch
        {
            ThrottleReplayAction.SetValue => Value.HasValue && float.IsFinite(Value.Value),
            ThrottleReplayAction.IncreasePressed or ThrottleReplayAction.IncreaseReleased
                or ThrottleReplayAction.DecreasePressed or ThrottleReplayAction.DecreaseReleased
                or ThrottleReplayAction.ToZero => !Value.HasValue,
            _ => false,
        };
    }
}