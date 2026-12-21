using System.Text.Json.Serialization;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class MarkerResult : VerificationResult<MarkerActual, MarkerActual>
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ReplayDiagnostics Diagnostics { get; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? WeatherLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? AdhesionLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? SlipperyTrackLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? CommandLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ActivityTrafficBestEffort { get; init; }

        public MarkerResult(VerificationOutcome outcome, MarkerActual actual, string message, ReplayDiagnostics diagnostics)
            : base(VerificationSchemas.MarkerV1, VerificationCommand.InspectMarker, outcome, actual, null, message)
        {
            Diagnostics = diagnostics;
        }

        [JsonDerivedType(typeof(TrustedHandoffDiagnostics))]
        [JsonDerivedType(typeof(InterimCheckpointDiagnostics))]
        internal abstract record ReplayDiagnostics
        {
            public required long JournalFrameBytes { get; init; }
            public required long SpoolBytes { get; init; }

            public abstract bool EarlierHistoryVerified { get; }
        }

        internal sealed record TrustedHandoffDiagnostics : ReplayDiagnostics
        {
            public required int TrustedSegment { get; init; }
            public override bool EarlierHistoryVerified => false;
        }

        internal sealed record InterimCheckpointDiagnostics : ReplayDiagnostics
        {
            public required int? InterimCheckpointSegment { get; init; }
            public required long? InterimCheckpointBatch { get; init; }
            public bool FellBackToOrigin => !InterimCheckpointSegment.HasValue;
            public override bool EarlierHistoryVerified => true;
        }
    }
}