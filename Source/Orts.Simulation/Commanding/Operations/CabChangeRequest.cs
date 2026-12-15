using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A transition between exact cabs in the original player consist.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CabChangeRequest
    {
        /// <summary>The original player train's runtime number.</summary>
        public required int? TrainNumber { get; init; }

        /// <summary>The train's control authority before switching.</summary>
        public required TrainControlMode? ControlMode { get; init; }

        /// <summary>The ordered car identities, orientations, and cab availability before switching.</summary>
        public required string ConsistFingerprint { get; init; }

        /// <summary>The locomotive being vacated.</summary>
        public required string SourceCarId { get; init; }

        /// <summary>Whether the source is the locomotive's rear cab.</summary>
        public required bool? SourceRearCab { get; init; }

        /// <summary>The locomotive taking control.</summary>
        public required string TargetCarId { get; init; }

        /// <summary>Whether the target is the locomotive's rear cab.</summary>
        public required bool? TargetRearCab { get; init; }

        internal bool PayloadValid() => TrainNumber >= 0 && IsSupportedMode(ControlMode)
            && !string.IsNullOrWhiteSpace(ConsistFingerprint) && !string.IsNullOrWhiteSpace(SourceCarId)
            && !string.IsNullOrWhiteSpace(TargetCarId) && SourceRearCab.HasValue && TargetRearCab.HasValue
            && (SourceCarId != TargetCarId || SourceRearCab != TargetRearCab);

        internal bool IsSameLocomotiveJournalChange() => PayloadValid() && ControlMode == TrainControlMode.Explorer && SourceCarId == TargetCarId;

        internal static bool IsSupportedMode(TrainControlMode? mode) => mode is TrainControlMode.Explorer or TrainControlMode.Manual
            or TrainControlMode.AutoSignal or TrainControlMode.AutoNode;
    }
}
