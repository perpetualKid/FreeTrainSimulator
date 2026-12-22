using System;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Position;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>The bounded portion of a pinned save used for discovery, not proof that the save can be restored.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public partial record GameSaveHeader
    {
        [MemoryPackIgnore]
        public string ImportedFolderName { get; init; }
        public string GameVersion { get; init; } = VersionInfo.Version;
        public string Route { get; init; }
        public string Path { get; init; }
        public bool MultiplayerGame { get; init; }
        public double GameTime { get; init; }
        public DateTime RealSaveTime { get; init; }
        public WorldLocation InitialLocation { get; init; }
        public WorldLocation PlayerLocation { get; init; }
        public bool DebriefEvaluation { get; init; }

        /// <summary>The driving session that produced this save, when known.</summary>
        public DrivingSessionMetadata DrivingSession { get; init; }
    }
}