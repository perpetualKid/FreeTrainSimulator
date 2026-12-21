using System;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Identifies one driving session across saves and journal runs.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DrivingSessionMetadata
    {
        /// <summary>The stable identity of the driving session, independent of recording.</summary>
        public Guid SessionId { get; init; }

        /// <summary>The original content folder identifier.</summary>
        public string FolderName { get; init; }

        /// <summary>The original route identifier.</summary>
        public string RouteId { get; init; }

        /// <summary>The original driving mode.</summary>
        public ActivityType Mode { get; init; }

        /// <summary>The activity, Explore path, or timetable set identifier.</summary>
        public string ScenarioId { get; init; }
    }
}
