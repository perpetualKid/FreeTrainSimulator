using System;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReplayJournalHeader
    {
        /// <summary>Gets the earliest application version allowed to read this journal.</summary>
        public string Version { get; }
        /// <summary>Gets the identity of this recording branch.</summary>
        public Guid SessionId { get; }
        /// <summary>Gets the identity of the starting snapshot or initialization context.</summary>
        public Guid BaselineId { get; }
        /// <summary>Gets the simulation clock at the baseline.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the previous segment's drained boundary in this session, if this baseline followed a handoff.</summary>
        public ReplayJournalPredecessor Predecessor { get; }

        public ReplayJournalHeader(string version, Guid sessionId, Guid baselineId, double clockTime, ReplayJournalPredecessor predecessor)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(version);
            if (sessionId == Guid.Empty || baselineId == Guid.Empty)
                throw new ArgumentException("Journal session and baseline identities must be set.");
            if (!double.IsFinite(clockTime))
                throw new ArgumentOutOfRangeException(nameof(clockTime));
            if (predecessor?.BaselineId == baselineId)
                throw new ArgumentException("A successor journal must have a distinct baseline identity.", nameof(predecessor));
            Version = version;
            SessionId = sessionId;
            BaselineId = baselineId;
            ClockTime = clockTime;
            Predecessor = predecessor;
        }
    }
}