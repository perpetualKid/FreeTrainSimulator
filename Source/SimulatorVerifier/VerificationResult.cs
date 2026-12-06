using System;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal sealed class VerificationResult<TActual, TExpected>
    {
        public string Schema { get; }
        public VerificationCommand Command { get; }
        public VerificationOutcome Outcome { get; }
        public int ExitCode { get; }
        public TActual Actual { get; }
        public TExpected Expected { get; }
        public string Message { get; }

        public VerificationResult(string schema, VerificationCommand command, VerificationOutcome outcome, TActual actual, TExpected expected, string message)
        {
            Schema = schema;
            Command = command;
            if (!Enum.IsDefined(outcome))
                throw new ArgumentOutOfRangeException(nameof(outcome));

            Outcome = outcome;
            ExitCode = outcome == VerificationOutcome.Inspected ? 0 : (int)outcome;
            Actual = actual;
            Expected = expected;
            Message = message;
        }
    }
}
