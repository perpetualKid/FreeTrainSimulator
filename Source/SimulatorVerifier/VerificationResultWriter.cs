using System.Text.Json;

namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class VerificationResultWriter
    {
        private static readonly JsonSerializerOptions jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };

        public static void Write(JournalResult result, bool json)
        {
            if (json)
                WriteJson(result);
            else
                WriteText(result.ExitCode, result.Message);
        }

        public static void Write(MarkerResult result, bool json)
        {
            if (json)
                WriteJson(result);
            else
                WriteText(result.ExitCode, result.Message);
        }

        public static void Write<TActual, TExpected>(VerificationResult<TActual, TExpected> result, bool json)
        {
            if (json)
                WriteJson(result);
            else
                WriteText(result.ExitCode, result.Message);
        }

        private static void WriteJson<TResult>(TResult result)
        {
            System.Console.Out.WriteLine(JsonSerializer.Serialize(result, jsonOptions));
        }

        private static void WriteText(int exitCode, string message)
        {
            if (exitCode == 0)
                System.Console.Out.WriteLine(message);
            else
                System.Console.Error.WriteLine(message);
        }
    }
}
