using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Recovery;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.Persistence
{
    /// <summary>Finds pinned checkpoints associated with sessions already admitted by recovery discovery.</summary>
    public static class SaveTimelineCatalog
    {
        /// <summary>Reads same-stem save links from the given folder, newest checkpoint first per session.</summary>
        public static async Task<ILookup<Guid, SaveTimelineCheckpoint>> DiscoverAsync(string saveFolder, ImmutableArray<RecoveryCandidate> sessions, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImmutableHashSet<Guid> sessionIds = sessions.Select(session => Guid.ParseExact(Path.GetFileName(session.FolderPath), "N")).ToImmutableHashSet();
            ImmutableArray<(Guid SessionId, SaveTimelineCheckpoint Checkpoint, DateTime SavedAt)>.Builder saves = ImmutableArray.CreateBuilder<(Guid, SaveTimelineCheckpoint, DateTime)>();
            if (!sessionIds.IsEmpty)
            {
                foreach (string linkPath in Directory.EnumerateFiles(saveFolder, "*" + FileNameExtensions.TimelineFile))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        (Guid sessionId, bool hasMarkerLink) = await GameSaveFile.ReadTimelineLinkAsync(linkPath, cancellationToken).ConfigureAwait(false);
                        if (!sessionIds.Contains(sessionId))
                            continue;

                        string savePath = Path.ChangeExtension(linkPath, FileNameExtensions.SaveFile);
                        GameSaveState snapshot = await GameSaveState.FromFile<GameSaveState>(savePath, cancellationToken).ConfigureAwait(false);
                        if (snapshot?.Valid == true && !snapshot.MultiplayerGame && snapshot.SimulatorSaveState != null
                            && snapshot.ViewerSaveState != null && snapshot.ProfileSelections?.ActivityType == ActivityType.Explorer)
                            saves.Add((sessionId, new SaveTimelineCheckpoint { SavePath = savePath, HasMarkerLink = hasMarkerLink }, snapshot.RealSaveTime));
                        else
                            Trace.TraceWarning($"Ignoring timeline link '{linkPath}': the checkpoint is not a valid single-player Explore save.");
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or MemoryPackSerializationException)
                    {
                        Trace.TraceWarning($"Could not read linked checkpoint for '{linkPath}': {error.Message}");
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return saves.OrderByDescending(save => save.SavedAt).ThenBy(save => save.Checkpoint.SavePath, StringComparer.Ordinal)
                .ToLookup(save => save.SessionId, save => save.Checkpoint);
        }
    }
}