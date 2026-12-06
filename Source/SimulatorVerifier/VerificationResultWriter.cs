using System.Text.Json;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class VerificationResultWriter
    {
        private static readonly JsonSerializerOptions jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };

        public static void Write<TActual, TExpected>(VerificationResult<TActual, TExpected> result, bool json)
        {
            if (json)
            {
                System.Console.Out.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
                return;
            }

            if (result.Outcome == VerificationOutcome.Passed)
                System.Console.Out.WriteLine(result.Message);
            else
                System.Console.Error.WriteLine(result.Message);
        }
    }
}
