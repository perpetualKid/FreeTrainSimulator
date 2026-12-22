using System;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>A discovered native save in the Resume list, not a persisted model.</summary>
    public sealed record GameSaveEntry : ModelBase
    {
        /// <summary>The saved metadata, or null if the header could not be read.</summary>
        public GameSaveHeader Header { get; internal init; }
        public string ImportedFolderName { get; internal init; }
        public override RouteModelHeader Parent => _parent as RouteModelHeader;

        internal DateTime InvalidFileTime { get; init; }

        public DrivingSessionMetadata DrivingSession => Header?.DrivingSession;
        /// <summary>Name of the route for this save-point.</summary>
        public string Route => Header != null ? Header.Route : Parent?.Id;
        /// <summary>Name of the path used when the game was saved.</summary>
        public string Path => Header != null ? Header.Path : "<Invalid Savepoint>";
        /// <summary>In-simulation elapsed game time at the moment of save.</summary>
        public TimeSpan GameTime => Header == null ? TimeSpan.Zero : DateTime.MinValue.AddSeconds(Header.GameTime).TimeOfDay;
        /// <summary>Wall-clock time when the save was created.</summary>
        public DateTime RealTime => Header == null ? InvalidFileTime : Header.RealSaveTime.ToLocalTime();
        /// <summary>World tile the player train was located on.</summary>
        public Tile CurrentTile => Header == null ? Tile.Zero : Header.PlayerLocation.Tile;
        /// <summary>Total distance the player train had travelled (metres).</summary>
        public double DistanceTravelled => Header == null ? 0 : Math.Sqrt(WorldLocation.GetDistanceSquared(Header.PlayerLocation, Header.InitialLocation));
        /// <summary>Three-state validity flag: <see langword="null"/> = unknown, <see langword="true"/> = valid, <see langword="false"/> = invalid.</summary>
        public bool? ValidState { get; internal init; }
        /// <summary>Indicates whether this save-point was from a multiplayer session.</summary>
        public bool MultiplayerGame => Header?.MultiplayerGame ?? false;
        /// <summary>Indicates whether debrief evaluation data was recorded.</summary>
        public bool DebriefEvaluation => Header?.DebriefEvaluation ?? false;
    }
}
