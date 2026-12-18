using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>A player reset accepted for a specific train, lead vehicle, and out-of-control state.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record OutOfControlResetRequest
    {
        /// <summary>The player train's runtime number.</summary>
        public required int? TrainNumber { get; init; }

        /// <summary>The lead locomotive's slot in the ordered consist.</summary>
        public required int? LeadIndex { get; init; }

        /// <summary>The lead locomotive's consist identifier.</summary>
        public required string LeadCarId { get; init; }

        /// <summary>The lead locomotive's normalized trainsets-relative path.</summary>
        public required string LeadStockPath { get; init; }

        /// <summary>The reason that made the reset available.</summary>
        public required OutOfControlReason? Reason { get; init; }

        /// <summary>The pre-incident train mode used by the native reset.</summary>
        public required TrainControlMode? ModeBeforeIncident { get; init; }

        /// <summary>The signal index or junction circuit index, interpreted according to the reason.</summary>
        public required int? IncidentAssetIndex { get; init; }

        /// <summary>The legacy Explore key does not notify the train-control script of a manual reset.</summary>
        public bool LegacyExploreKey { get; init; }

        internal bool PayloadValid() => TrainNumber.HasValue && LeadIndex >= 0 && IncidentAssetIndex >= 0
            && !string.IsNullOrWhiteSpace(LeadCarId) && !string.IsNullOrWhiteSpace(LeadStockPath)
            && Reason is OutOfControlReason.PassedAtDanger or OutOfControlReason.RearPassedAtDanger or OutOfControlReason.MisalignedSwitch
            && (!LegacyExploreKey || ModeBeforeIncident == TrainControlMode.Explorer)
            && ModeBeforeIncident is TrainControlMode.AutoNode or TrainControlMode.AutoSignal or TrainControlMode.Explorer or TrainControlMode.Manual;
    }
}