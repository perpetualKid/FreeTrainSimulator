using System;
using System.IO;

namespace Orts.Simulation.Signalling
{
    /// <summary>The signalling topology in the snapshot does not match the installed route.</summary>
    public sealed class SavedRouteTopologyMismatchException : IOException
    {
        public SavedRouteTopologyMismatchException()
        {
        }

        public SavedRouteTopologyMismatchException(string message) : base(message)
        {
        }

        public SavedRouteTopologyMismatchException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}