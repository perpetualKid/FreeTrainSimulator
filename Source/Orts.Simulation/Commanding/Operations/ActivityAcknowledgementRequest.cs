using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    /// <summary>Acknowledges a specific occurrence of an authored activity event.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ActivityAcknowledgementRequest
    {
        /// <summary>The authored event's position, disambiguating duplicate IDs or labels.</summary>
        public required int? EventIndex { get; init; }

        /// <summary>The activity definition's event ID at the recorded position.</summary>
        public required int? EventId { get; init; }

        /// <summary>The one-based native trigger count, distinguishing reversible event occurrences.</summary>
        public required int? TriggerCount { get; init; }

        /// <summary>Elapsed wall time in the live activity popup before acknowledgement.</summary>
        public required double? PauseDurationSeconds { get; init; }

        internal bool PayloadValid() => EventIndex >= 0 && EventId.HasValue && TriggerCount > 0 && PauseDurationSeconds.HasValue && double.IsFinite(PauseDurationSeconds.Value) && PauseDurationSeconds.Value >= 0;
    }
}
