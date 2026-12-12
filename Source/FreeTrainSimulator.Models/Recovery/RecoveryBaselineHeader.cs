using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>Display metadata stored independently of the recovery snapshot.</summary>
    [MemoryPackable]
    internal sealed partial record RecoveryBaselineHeader
    {
        /// <summary>The recording session that owns this header.</summary>
        public required Guid SessionId { get; init; }

        /// <summary>The recorded launch mode.</summary>
        public required ActivityType Mode { get; init; }

        /// <summary>The launch details shown in the recovery browser.</summary>
        public required RecoverySummary Summary { get; init; }
    }
}