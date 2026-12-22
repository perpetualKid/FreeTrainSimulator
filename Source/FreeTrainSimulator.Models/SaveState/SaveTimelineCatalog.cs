using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Recovery;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Finds pinned checkpoints associated with sessions already admitted by recovery discovery.</summary>
    public static partial class SaveTimelineCatalog
    {
        /// <summary>Finds recording profile names for exact links with a local origin, without reading save or journal payloads.</summary>
        public static Task<ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)>> DiscoverLocalReplayCheckpointsAsync(ImmutableArray<string> savePaths, string recoveryFolder, CancellationToken cancellationToken) =>
            DiscoverLocalReplayCheckpointsAsync(savePaths, recoveryFolder, null, cancellationToken);

        /// <summary>Finds exact local links whose origin summary matches the selected save mode.</summary>
        public static async Task<ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)>> DiscoverLocalReplayCheckpointsAsync(ImmutableArray<string> savePaths, string recoveryFolder, ActivityType? mode, CancellationToken cancellationToken)
        {
            ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)>.Builder checkpoints =
                ImmutableDictionary.CreateBuilder<string, (Guid, Guid, string)>(StringComparer.OrdinalIgnoreCase);
            Dictionary<Guid, string> recordingProfiles = new Dictionary<Guid, string>();
            foreach (string savePath in savePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string linkPath = Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile);
                if (!File.Exists(linkPath))
                    continue;

                try
                {
                    (Guid sessionId, Guid marker) = await GameSaveModelHandler.ReadTimelineMarkerAsync(linkPath, cancellationToken).ConfigureAwait(false);
                    if (marker == Guid.Empty)
                        continue;

                    if (!recordingProfiles.TryGetValue(sessionId, out string profileName))
                    {
                        string folder = RecoverySessionStorage.ResolveSessionFolder(recoveryFolder, sessionId);
                        if (File.Exists(Path.Combine(folder, "0001.journal")))
                        {
                            RecoverySummary summary = await RecoveryCatalog.ReadOriginSummaryAsync(folder, cancellationToken).ConfigureAwait(false);
                            if (!mode.HasValue || summary?.Mode == mode.Value)
                                profileName = summary?.ProfileName;
                        }
                        recordingProfiles.Add(sessionId, profileName);
                    }
                    if (!string.IsNullOrWhiteSpace(profileName))
                        checkpoints[savePath] = (sessionId, marker, profileName);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    LogLocalReplayMetadataReadFailure(ApplicationSession.GetLogger(typeof(SaveTimelineCatalog)), linkPath, error.Message);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return checkpoints.ToImmutable();
        }

        /// <summary>Reads same-stem save links, newest file write first per session, without opening the saves.</summary>
        public static Task<ILookup<Guid, SaveTimelineCheckpoint>> DiscoverAsync(string saveFolder, ImmutableArray<RecoveryCandidate> sessions, CancellationToken cancellationToken) =>
            DiscoverAsync(saveFolder, sessions, includeDedicatedFolder: false, cancellationToken);

        /// <summary>Discovers checkpoints, optionally including the proposed dedicated Saves directory.</summary>
        public static async Task<ILookup<Guid, SaveTimelineCheckpoint>> DiscoverAsync(string saveFolder, ImmutableArray<RecoveryCandidate> sessions, bool includeDedicatedFolder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImmutableHashSet<Guid> sessionIds = sessions.Select(session => Guid.ParseExact(Path.GetFileName(session.FolderPath), "N")).ToImmutableHashSet();
            ImmutableArray<(Guid SessionId, SaveTimelineCheckpoint Checkpoint, DateTime SavedAt)>.Builder saves = ImmutableArray.CreateBuilder<(Guid, SaveTimelineCheckpoint, DateTime)>();
            if (!sessionIds.IsEmpty)
            {
                foreach (string linkPath in SaveFileResolver.EnumerateTimelineLinks(saveFolder, includeDedicatedFolder))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        (Guid sessionId, bool hasMarkerLink) = await GameSaveModelHandler.ReadTimelineLinkAsync(linkPath, cancellationToken).ConfigureAwait(false);
                        if (!sessionIds.Contains(sessionId))
                            continue;

                        FileInfo save = new FileInfo(Path.ChangeExtension(linkPath, FileNameExtensions.SaveFile));
                        if (save.Length == 0)
                        {
                            LogEmptyLinkedCheckpoint(ApplicationSession.GetLogger(typeof(SaveTimelineCatalog)), linkPath);
                            continue;
                        }
                        saves.Add((sessionId, new SaveTimelineCheckpoint { SavePath = save.FullName, HasMarkerLink = hasMarkerLink }, save.LastWriteTimeUtc));
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        LogLinkedCheckpointReadFailure(ApplicationSession.GetLogger(typeof(SaveTimelineCatalog)), linkPath, error.Message);
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return saves.OrderByDescending(save => save.SavedAt).ThenBy(save => save.Checkpoint.SavePath, StringComparer.Ordinal)
                .ToLookup(save => save.SessionId, save => save.Checkpoint);
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not read local checkpoint replay metadata for '{LinkPath}': {ErrorMessage}")]
        private static partial void LogLocalReplayMetadataReadFailure(ILogger logger, string linkPath, string errorMessage);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Ignoring timeline link '{LinkPath}': the checkpoint file is empty.")]
        private static partial void LogEmptyLinkedCheckpoint(ILogger logger, string linkPath);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not read linked checkpoint for '{LinkPath}': {ErrorMessage}")]
        private static partial void LogLinkedCheckpointReadFailure(ILogger logger, string linkPath, string errorMessage);
    }
}