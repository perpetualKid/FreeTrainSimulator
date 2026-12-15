using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A stationary split at an exact edge of the original player consist.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record UncoupleRequest
    {
        /// <summary>The original player train's runtime number.</summary>
        public required int? TrainNumber { get; init; }

        /// <summary>The train's control authority before splitting.</summary>
        public required TrainControlMode? ControlMode { get; init; }

        /// <summary>The ordered car identities and orientations before splitting.</summary>
        public required string ConsistFingerprint { get; init; }

        /// <summary>The lead locomotive that determines which portion retains player authority.</summary>
        public required string LeadCarId { get; init; }

        /// <summary>Whether the active cab is the lead locomotive's rear cab.</summary>
        public required bool? LeadRearCab { get; init; }

        /// <summary>The two adjacent cars, in front-to-rear order.</summary>
        public required string FrontCarId { get; init; }
        public required string RearCarId { get; init; }

        /// <summary>The track circuit containing both ends of the consist.</summary>
        public required int? CircuitIndex { get; init; }

        /// <summary>The track direction and offset of each end, before the split.</summary>
        public required TrackDirection? FrontDirection { get; init; }
        public required TrackDirection? RearDirection { get; init; }
        public required float? FrontOffset { get; init; }
        public required float? RearOffset { get; init; }

        internal bool PayloadValid() => TrainNumber >= 0 && IsSupportedMode(ControlMode)
            && !string.IsNullOrWhiteSpace(ConsistFingerprint) && !string.IsNullOrWhiteSpace(LeadCarId) && LeadRearCab.HasValue
            && !string.IsNullOrWhiteSpace(FrontCarId) && !string.IsNullOrWhiteSpace(RearCarId) && FrontCarId != RearCarId
            && CircuitIndex > 0 && FrontDirection.HasValue && Enum.IsDefined(FrontDirection.Value)
            && RearDirection.HasValue && Enum.IsDefined(RearDirection.Value)
            && FrontOffset.HasValue && float.IsFinite(FrontOffset.Value) && RearOffset.HasValue && float.IsFinite(RearOffset.Value);

        internal static bool IsSupportedMode(TrainControlMode? mode) => mode is TrainControlMode.Manual or TrainControlMode.Explorer;
    }
}
