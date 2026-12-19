using System.Collections.Immutable;

namespace Orts.Simulation.Commanding.Replay
{
    /// <summary>Validated manual replay history independent of any simulator or command log.</summary>
    public sealed record ReplayHistorySnapshot
    {
        /// <summary>Gets the entries in their original recording order, including the terminal save marker.</summary>
        public ImmutableArray<IReplayEntry> Entries { get; }

        /// <summary>Gets whether the recording omitted camera history.</summary>
        public bool CameraHistoryOmitted { get; }

        internal ReplayHistorySnapshot(ImmutableArray<IReplayEntry> entries, bool cameraHistoryOmitted)
        {
            Entries = entries;
            CameraHistoryOmitted = cameraHistoryOmitted;
        }
    }
}