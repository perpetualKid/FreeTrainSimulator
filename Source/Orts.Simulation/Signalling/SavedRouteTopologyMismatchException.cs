using System.IO;

namespace Orts.Simulation.Signalling
{
    /// <summary>The signalling topology in the snapshot does not match the installed route.</summary>
    public sealed class SavedRouteTopologyMismatchException : IOException
    {
        internal SavedRouteTopologyMismatchException(string message) : base(message)
        {
        }
    }
}