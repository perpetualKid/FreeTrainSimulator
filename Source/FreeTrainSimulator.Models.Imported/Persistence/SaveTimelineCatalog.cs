using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;

namespace FreeTrainSimulator.Models.Imported.Persistence
{
    /// <summary>Finds pinned checkpoints associated with sessions already admitted by recovery discovery.</summary>
    public static class SaveTimelineCatalog
    {
        /// <summary>Reads same-stem save links, newest file write first per session, without opening the saves.</summary>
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

                        FileInfo save = new FileInfo(Path.ChangeExtension(linkPath, FileNameExtensions.SaveFile));
                        if (save.Length == 0)
                        {
                            Trace.TraceWarning($"Ignoring timeline link '{linkPath}': the checkpoint file is empty.");
                            continue;
                        }
                        saves.Add((sessionId, new SaveTimelineCheckpoint { SavePath = save.FullName, HasMarkerLink = hasMarkerLink }, save.LastWriteTimeUtc));
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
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