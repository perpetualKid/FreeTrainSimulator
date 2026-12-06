using System;
using System.Threading.Tasks;

[assembly: CLSCompliant(false)]
namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            return await VerifierCommandLine.InvokeAsync(args).ConfigureAwait(false);
        }
    }
}
