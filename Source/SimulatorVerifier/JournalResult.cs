using System.Text.Json.Serialization;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class JournalResult : VerificationResult<JournalActual, JournalExpected>
    {
        public JournalDiagnostics Diagnostics { get; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? WeatherLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? AdhesionLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? SlipperyTrackLimitationClock { get; init; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? CommandLimitationClock { get; init; }

        public JournalResult(VerificationCommand command, VerificationOutcome outcome, JournalActual actual, JournalExpected expected, string message, JournalDiagnostics diagnostics)
            : base(VerificationSchemas.JournalV1, command, outcome, actual, expected, message)
        {
            Diagnostics = diagnostics;
        }
    }
}