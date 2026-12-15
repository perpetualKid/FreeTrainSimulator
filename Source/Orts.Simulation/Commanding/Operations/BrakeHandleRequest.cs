using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record BrakeHandleRequest
    {
        /// <summary>Gets the player locomotive handle to operate.</summary>
        public required BrakeHandle Handle { get; init; }

        /// <summary>Gets the native controller action.</summary>
        public required BrakeHandleAction Action { get; init; }

        /// <summary>Gets the requested direct cab value, absent for key edges.</summary>
        public float? Value { get; init; }

        internal bool PayloadValid() => Handle != BrakeHandle.None && Enum.IsDefined(Handle) && (Action switch
        {
            BrakeHandleAction.StartIncrease or BrakeHandleAction.StartDecrease or BrakeHandleAction.StopIncrease or BrakeHandleAction.StopDecrease => !Value.HasValue,
            BrakeHandleAction.SetValue => Value.HasValue && float.IsFinite(Value.Value),
            _ => false,
        });
    }
}