using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>Reads and publishes native saves and their optional timeline associations.</summary>
    internal static partial class GameSaveModelHandler
    {
        /// <summary>Publishes a native save without replacing an existing checkpoint.</summary>
        internal static Task PublishNewAsync(string path, GameSaveState snapshot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            return GameSaveFilePersistence.PublishNewAsync(path, snapshot, cancellationToken);
        }

        /// <summary>Publishes the native save and returns a digest of the staged bytes, or null if hashing fails.</summary>
        internal static async Task<byte[]> PublishNewWithDigestAsync(string path, GameSaveState snapshot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            return await GameSaveFilePersistence.PublishNewWithDigestAsync(path, snapshot,
                error => LogJournalMarkerBindingFailure(ApplicationSession.GetLogger(typeof(GameSaveModelHandler)), path, error), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Publishes the standalone save, then returns the independent timeline publication task. The inner task reports whether a marker was linked.</summary>
        internal static async Task<Task<bool>> PublishNewWithTimelineAsync(string path, GameSaveState snapshot, Guid sessionId, Guid checkpointId, Task<bool> markerDurability, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(markerDurability);
            byte[] digest = null;
            if (!markerDurability.IsCompletedSuccessfully || await markerDurability.ConfigureAwait(false))
                digest = await PublishNewWithDigestAsync(path, snapshot, cancellationToken).ConfigureAwait(false);
            else
                await PublishNewAsync(path, snapshot, cancellationToken).ConfigureAwait(false);

            return PublishTimelineAfterCommitAsync();

            async Task<bool> PublishTimelineAfterCommitAsync()
            {
                try
                {
                    if (digest != null && await markerDurability.ConfigureAwait(false))
                    {
                        await PublishMarkerTimelineLinkAsync(path, sessionId, checkpointId, digest, cancellationToken).ConfigureAwait(false);
                        return true;
                    }
                    await PublishTimelineLinkAsync(path, sessionId, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    LogTimelineMetadataFailure(ApplicationSession.GetLogger(typeof(GameSaveModelHandler)), path, error);
                }
                return false;
            }
        }

        /// <summary>Reads a native save in the current format.</summary>
        internal static Task<GameSaveState> ReadAsync(string path, CancellationToken cancellationToken) =>
            GameSaveFilePersistence.ReadAsync(path, cancellationToken);

        /// <summary>Reads only the bounded metadata fields. Returns null when the embedded version is unsupported.</summary>
        internal static async Task<GameSaveHeader> ReadHeaderAsync(string path, CancellationToken cancellationToken)
        {
            GameSaveHeader metadata = await HeaderModelHandler<GameSaveHeader>.ReadAsync(path, GameSaveFilePersistence.MaxMetadataLength, cancellationToken).ConfigureAwait(false);
            if (!GameSaveFilePersistence.IsSupportedVersion(metadata))
                return null;
            GameSaveFilePersistence.ValidateGameTime(metadata);
            return metadata;
        }

        /// <summary>Associates a published save with a recovery session, without claiming journal coverage.</summary>
        internal static Task PublishTimelineLinkAsync(string savePath, Guid recoverySessionId, CancellationToken cancellationToken) =>
            GameSaveFilePersistence.PublishTimelineLinkAsync(savePath, recoverySessionId, cancellationToken);

        /// <summary>Associates an admitted marker with the exact bytes of its published save. Does not assert journal durability.</summary>
        internal static Task PublishMarkerTimelineLinkAsync(string savePath, Guid sessionId, Guid checkpointId, ReadOnlyMemory<byte> digest, CancellationToken cancellationToken) =>
            GameSaveFilePersistence.PublishMarkerTimelineLinkAsync(savePath, sessionId, checkpointId, digest, cancellationToken);

        internal static async Task<(Guid SessionId, bool HasMarkerLink)> ReadTimelineLinkAsync(string path, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, _) = await GameSaveFilePersistence.ReadTimelineLinkAsync(path, cancellationToken).ConfigureAwait(false);
            return (sessionId, checkpointId != Guid.Empty);
        }

        /// <summary>Reads the session and marker identities without opening the save.</summary>
        internal static async Task<(Guid SessionId, Guid CheckpointId)> ReadTimelineMarkerAsync(string path, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, _) = await GameSaveFilePersistence.ReadTimelineLinkAsync(path, cancellationToken).ConfigureAwait(false);
            return (sessionId, checkpointId);
        }

        /// <summary>Reads the save that matches its candidate marker link, holding a read lock across validation and decode.</summary>
        internal static Task<(Guid SessionId, Guid CheckpointId, GameSaveState Snapshot)> ReadMarkerCheckpointAsync(string savePath, CancellationToken cancellationToken) =>
            GameSaveFilePersistence.ReadMarkerCheckpointAsync(savePath, cancellationToken);

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not bind saved checkpoint '{Path}' to its journal marker")]
        private static partial void LogJournalMarkerBindingFailure(ILogger logger, string path, Exception error);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Game saved without timeline metadata for '{Path}'")]
        private static partial void LogTimelineMetadataFailure(ILogger logger, string path, Exception error);
    }
}