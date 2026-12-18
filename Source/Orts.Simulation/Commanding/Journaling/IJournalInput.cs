using Orts.Simulation.Commanding.Replay;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Passive, already-applied input captured for the command journal.</summary>
    internal interface IJournalInput : IReplayEntry
    {
        /// <summary>Checks decoded payload constraints not already enforced by construction, without simulator state.</summary>
        bool PayloadValid();
    }
}