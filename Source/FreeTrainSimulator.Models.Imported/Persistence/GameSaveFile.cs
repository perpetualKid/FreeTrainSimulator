using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.Persistence
{
    /// <summary>Reads and publishes native saves and their optional timeline associations.</summary>
    public static class GameSaveFile
    {
        private const int GuidSize = 16;
        private static ReadOnlySpan<byte> TimelineSignature => "FTSTL1"u8;
        private static ReadOnlySpan<byte> MarkerTimelineSignature => "FTSTL2"u8;

        /// <summary>Publishes a native save without replacing an existing checkpoint.</summary>
        public static Task PublishNewAsync(string path, GameSaveState snapshot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            return PublishFileAsync(path, async (stream, token) =>
                await MemoryPackSerializer.SerializeAsync(stream, snapshot, null, token).ConfigureAwait(false), cancellationToken);
        }

        /// <summary>Publishes the native save and returns a digest of the staged bytes, or null if hashing fails.</summary>
        public static async Task<byte[]> PublishNewWithDigestAsync(string path, GameSaveState snapshot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            byte[] digest = null;
            await PublishFileAsync(path, async (stream, token) =>
            {
                await MemoryPackSerializer.SerializeAsync(stream, snapshot, null, token).ConfigureAwait(false);
                try
                {
                    stream.Position = 0;
                    digest = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
                }
                catch (IOException error)
                {
                    Trace.TraceWarning($"Could not bind saved checkpoint '{path}' to its journal marker: {error}");
                }
            }, cancellationToken).ConfigureAwait(false);
            return digest;
        }

        /// <summary>Publishes the standalone save, then returns the independent timeline publication task. The inner task reports whether a marker was linked.</summary>
        public static async Task<Task<bool>> PublishNewWithTimelineAsync(string path, GameSaveState snapshot, Guid sessionId, Guid checkpointId, Task<bool> markerDurability, CancellationToken cancellationToken)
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
                    Trace.TraceWarning($"Game saved without timeline metadata for '{path}': {error}");
                }
                return false;
            }
        }

        /// <summary>Reads a native save in the current format.</summary>
        public static async Task<GameSaveState> ReadAsync(string path, CancellationToken cancellationToken)
        {
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                return await ReadSaveAsync(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<GameSaveState> ReadSaveAsync(FileStream stream, CancellationToken cancellationToken)
        {
            GameSaveState state;
            try
            {
                state = await MemoryPackSerializer.DeserializeAsync<GameSaveState>(stream, null, cancellationToken).ConfigureAwait(false);
            }
            catch (MemoryPackSerializationException error)
            {
                throw new InvalidDataException("The native save payload could not be decoded.", error);
            }
            return state?.Valid == true ? state : throw new InvalidDataException("The native save payload is missing its end marker.");
        }

        /// <summary>Associates a published save with a recovery session, without claiming journal coverage.</summary>
        public static Task PublishTimelineLinkAsync(string savePath, Guid recoverySessionId, CancellationToken cancellationToken)
        {
            if (recoverySessionId == Guid.Empty)
                throw new ArgumentException("A timeline link requires a recovery session ID.", nameof(recoverySessionId));

            byte[] payload = new byte[TimelineSignature.Length + GuidSize];
            TimelineSignature.CopyTo(payload);
            recoverySessionId.TryWriteBytes(payload.AsSpan(TimelineSignature.Length));
            return PublishFileAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), (stream, token) => stream.WriteAsync(payload, token), cancellationToken);
        }

        /// <summary>Associates an admitted marker with the exact bytes of its published save. Does not assert journal durability.</summary>
        public static Task PublishMarkerTimelineLinkAsync(string savePath, Guid sessionId, Guid checkpointId, ReadOnlyMemory<byte> digest, CancellationToken cancellationToken)
        {
            if (sessionId == Guid.Empty || checkpointId == Guid.Empty || digest.Length != SHA256.HashSizeInBytes)
                throw new ArgumentException("A marker link requires session and checkpoint IDs and a SHA-256 digest.");
            byte[] payload = new byte[MarkerTimelineSignature.Length + 2 * GuidSize + SHA256.HashSizeInBytes];
            MarkerTimelineSignature.CopyTo(payload);
            sessionId.TryWriteBytes(payload.AsSpan(MarkerTimelineSignature.Length));
            checkpointId.TryWriteBytes(payload.AsSpan(MarkerTimelineSignature.Length + GuidSize));
            digest.Span.CopyTo(payload.AsSpan(MarkerTimelineSignature.Length + 2 * GuidSize));
            return PublishFileAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), (stream, token) => stream.WriteAsync(payload, token), cancellationToken);
        }

        public static async Task<(Guid SessionId, bool HasMarkerLink)> ReadTimelineLinkAsync(string path, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, _) = await ReadTimelinePayloadAsync(path, cancellationToken).ConfigureAwait(false);
            return (sessionId, checkpointId != Guid.Empty);
        }

        /// <summary>Reads the session and marker identities without opening the save.</summary>
        public static async Task<(Guid SessionId, Guid CheckpointId)> ReadTimelineMarkerAsync(string path, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, _) = await ReadTimelinePayloadAsync(path, cancellationToken).ConfigureAwait(false);
            return (sessionId, checkpointId);
        }

        private static async Task<(Guid SessionId, Guid CheckpointId, byte[] Digest)> ReadTimelinePayloadAsync(string path, CancellationToken cancellationToken)
        {
            int legacyLength = TimelineSignature.Length + GuidSize;
            int markerLength = MarkerTimelineSignature.Length + 2 * GuidSize + SHA256.HashSizeInBytes;
            byte[] payload;
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                long length = stream.Length;
                if (length != legacyLength && length != markerLength)
                    throw new InvalidDataException("Unexpected save timeline link length.");
                payload = new byte[(int)length];
                await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            }
            bool marker = payload.Length == markerLength;
            if (!payload.AsSpan(0, TimelineSignature.Length).SequenceEqual(marker ? MarkerTimelineSignature : TimelineSignature))
                throw new InvalidDataException("Unknown save timeline link format.");

            Guid sessionId = new Guid(payload.AsSpan(TimelineSignature.Length, GuidSize));
            if (sessionId == Guid.Empty)
                throw new InvalidDataException("Missing save timeline session ID.");
            if (!marker)
                return (sessionId, Guid.Empty, null);
            Guid checkpointId = new Guid(payload.AsSpan(TimelineSignature.Length + GuidSize, GuidSize));
            return checkpointId == Guid.Empty ? throw new InvalidDataException("Missing save timeline marker ID.")
                : (sessionId, checkpointId, payload[(TimelineSignature.Length + 2 * GuidSize)..]);
        }

        /// <summary>Reads the save that matches its candidate marker link, holding a read lock across validation and decode.</summary>
        public static async Task<(Guid SessionId, Guid CheckpointId, GameSaveState Snapshot)> ReadMarkerCheckpointAsync(string savePath, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, byte[] digest) = await ReadTimelinePayloadAsync(
                Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), cancellationToken).ConfigureAwait(false);
            if (checkpointId == Guid.Empty)
                throw new InvalidDataException("The save has no marker binding.");
            FileStream stream = new FileStream(savePath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))  
            {
                byte[] observed = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
                if (!observed.AsSpan().SequenceEqual(digest))
                    throw new InvalidDataException("The save bytes do not match the journal marker binding.");
                stream.Position = 0;
                GameSaveState state = await ReadSaveAsync(stream, cancellationToken).ConfigureAwait(false);
                
                return state.SimulatorSaveState == null
                    ? throw new InvalidDataException("The marker binding does not identify a valid native checkpoint.")
                    : ((Guid SessionId, Guid CheckpointId, GameSaveState Snapshot))(sessionId, checkpointId, state);
            }
        }

        private static async Task PublishFileAsync(string path, Func<FileStream, CancellationToken, ValueTask> write, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.GetFullPath(path);
            // Keep staging out of both *.save discovery and the same-stem companion glob.
            string temporary = Path.Combine(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.save-staging.tmp");
            bool created = false;
            try
            {
                FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous);
                await using (stream.ConfigureAwait(false))
                {
                    created = true;
                    await write(stream, cancellationToken).ConfigureAwait(false);
                    await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destination);
                created = false;
            }
            finally
            {
                if (created)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not discard staged save file '{temporary}': {error}");
                    }
                }
            }
        }
    }
}