using System;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>A snapshot of on-disk recovery artifacts that passed preliminary discovery checks.</summary>
    public sealed record RecoveryCandidate
    {
        /// <summary>The absolute path identifying the session independently of its latest journal write.</summary>
        public string FolderPath { get; internal init; }

        /// <summary>The latest observed journal write time, in UTC.</summary>
        public DateTime LastWriteUtc { get; internal init; }

        /// <summary>Whether every retained pair passed the preliminary Recover listing checks.</summary>
        public bool RecoverAvailable { get; internal init; }

        internal RecoveryCandidate()
        {
        }
    }
}