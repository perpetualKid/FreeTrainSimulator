using System.Text.Json.Serialization;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class MarkerResult : VerificationResult<MarkerActual, MarkerActual>
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public TrustedHandoffDiagnostics Diagnostics { get; }

        public MarkerResult(VerificationOutcome outcome, MarkerActual actual, string message, TrustedHandoffDiagnostics diagnostics)
            : base(VerificationSchemas.MarkerV1, VerificationCommand.InspectMarker, outcome, actual, null, message)
        {
            Diagnostics = diagnostics;
        }

        internal sealed record TrustedHandoffDiagnostics
        {
            public required int TrustedSegment { get; init; }
            public bool EarlierHistoryVerified => false;
            public required long JournalFrameBytes { get; init; }
            public required long SpoolBytes { get; init; }
        }
    }
}