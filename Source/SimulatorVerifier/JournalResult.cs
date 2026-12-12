namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class JournalResult : VerificationResult<JournalActual, JournalExpected>
    {
        public JournalDiagnostics Diagnostics { get; }

        public JournalResult(VerificationCommand command, VerificationOutcome outcome, JournalActual actual, JournalExpected expected, string message, JournalDiagnostics diagnostics)
            : base(VerificationSchemas.JournalV1, command, outcome, actual, expected, message)
        {
            Diagnostics = diagnostics;
        }
    }
}