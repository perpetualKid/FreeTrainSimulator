using System;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;

using MemoryPack;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>Original launch details for display alongside a recovery candidate.</summary>
    [MemoryPackable]
    public sealed partial record RecoverySummary
    {
        /// <summary>The launch mode from the enclosing recovery header.</summary>
        [MemoryPackIgnore]
        public ActivityType Mode { get; init; }

        /// <summary>The original launcher content folder name.</summary>
        public required string ContentFolderName { get; init; }

        /// <summary>The route display name or its saved identifier.</summary>
        public required string RouteName { get; init; }

        /// <summary>The Explore path or authored Activity display name or identifier.</summary>
        public required string PathName { get; init; }

        /// <summary>The consist display name or its saved identifier.</summary>
        public required string ConsistName { get; init; }

        /// <summary>The selected start time, not the recovered simulation clock.</summary>
        public required TimeOnly StartTime { get; init; }

        /// <summary>The selected start season.</summary>
        public required SeasonType Season { get; init; }

        /// <summary>The selected start weather.</summary>
        public required WeatherType Weather { get; init; }

        /// <summary>The original profile name, when available.</summary>
        public string ProfileName { get; init; }

        /// <summary>The driving session that produced the journal, when known.</summary>
        public DrivingSessionMetadata DrivingSession { get; init; }

        internal RecoverySummary()
        {
        }
    }
}