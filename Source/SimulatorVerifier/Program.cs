using System;
using System.Threading.Tasks;

[assembly: CLSCompliant(false)]
namespace FreeTrainSimulator.SimulatorVerifier
{
    internal static class Program
    {
        private static Task<int> Main(string[] args) => VerifierCommandLine.InvokeAsync(args);
    }
}
