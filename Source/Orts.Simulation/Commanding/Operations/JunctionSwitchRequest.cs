using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A player switch request bound to the junction and authority observed at capture.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record JunctionSwitchRequest
    {
        /// <summary>The track database node, not its runtime circuit index.</summary>
        public required int? JunctionNodeIndex { get; init; }

        /// <summary>The runtime circuit corresponding to the recorded route node.</summary>
        public required int? CircuitIndex { get; init; }

        /// <summary>The player train's runtime number.</summary>
        public required int? TrainNumber { get; init; }

        /// <summary>The player train's mode when requesting the switch.</summary>
        public required TrainControlMode? ControlMode { get; init; }

        /// <summary>The selection direction, or null for a directly selected junction.</summary>
        public required Direction? RelativeDirection { get; init; }

        /// <summary>The direction of the player train's reservation, or null for a clear junction.</summary>
        public required Direction? ReservationDirection { get; init; }

        /// <summary>The native route position requested by the toggle.</summary>
        public required int? TargetRoute { get; init; }

        internal bool PayloadValid() => JunctionNodeIndex > 0 && CircuitIndex > 0 && TrainNumber.HasValue
            && ControlMode.HasValue && Enum.IsDefined(ControlMode.Value)
            && (RelativeDirection == null || ((RelativeDirection is Direction.Forward or Direction.Backward)
                && (ControlMode is TrainControlMode.Explorer or TrainControlMode.Manual)))
            && (ReservationDirection is null or Direction.Forward or Direction.Backward)
            && (RelativeDirection.HasValue || !ReservationDirection.HasValue)
            && TargetRoute is 0 or 1;
    }
}