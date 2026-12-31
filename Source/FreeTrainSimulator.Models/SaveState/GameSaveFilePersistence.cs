using System;
using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.IO;
using FreeTrainSimulator.Models.Handler;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Encodes and validates native snapshots and their timeline link files.</summary>
    internal static class GameSaveFilePersistence
    {
        internal const int MaxMetadataLength = 64 * 1024;
        private const string MinimumSaveVersion = "2.0.1-dev.620";
        private const int GuidSize = 16;
        private static ReadOnlySpan<byte> TimelineSignature => "FTSTL1"u8;
        private static ReadOnlySpan<byte> MarkerTimelineSignature => "FTSTL2"u8;

        internal static Task<GameSaveState> ReadAsync(string path, CancellationToken cancellationToken) =>
            FileStreamOperations.ReadAsync(path, FileShare.Read, 4096, FileOptions.Asynchronous, ReadSaveAsync, cancellationToken);

        internal static Task PublishNewAsync(string path, GameSaveState snapshot, CancellationToken cancellationToken) =>
            PublishFileAsync(path, (stream, token) => WriteSaveAsync(stream, snapshot, token), cancellationToken);

        internal static async Task<byte[]> PublishNewWithDigestAsync(string path, GameSaveState snapshot, Action<IOException> logDigestFailure, CancellationToken cancellationToken)
        {
            byte[] digest = null;
            await PublishFileAsync(path, async (stream, token) =>
            {
                await WriteSaveAsync(stream, snapshot, token).ConfigureAwait(false);
                try
                {
                    stream.Position = 0;
                    digest = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
                }
                catch (IOException error)
                {
                    logDigestFailure(error);
                }
            }, cancellationToken).ConfigureAwait(false);
            return digest;
        }

        private static async ValueTask WriteSaveAsync(FileStream stream, GameSaveState snapshot, CancellationToken cancellationToken)
        {
            ValidateVersion(snapshot);
            ValidateGameTime(snapshot);
            ValidateDebrief(snapshot, snapshot.Evaluation);
            await MemoryPackSerializer.SerializeAsync(stream, snapshot, null, cancellationToken).ConfigureAwait(false);

            // Reject oversized headers before publishing the staged save.
            stream.Position = 0;
            _ = await HeaderModelHandler<GameSaveHeader>.ReadAsync(stream, MaxMetadataLength, cancellationToken).ConfigureAwait(false);
        }

        internal static bool IsSupportedVersion(GameSaveHeader metadata) => metadata.GameVersion.Compare(MinimumSaveVersion) >= 0;

        private static void ValidateVersion(GameSaveHeader metadata)
        {
            if (!IsSupportedVersion(metadata))
                throw new InvalidDataException($"The save content version '{metadata.GameVersion}' is unsupported; the minimum supported version is '{MinimumSaveVersion}'.");
        }

        internal static void ValidateGameTime(GameSaveHeader metadata)
        {
            if (!double.IsFinite(metadata.GameTime) || metadata.GameTime < 0 || metadata.GameTime >= (DateTime.MaxValue - DateTime.MinValue).TotalSeconds)
                throw new InvalidDataException("The native save game time is outside the supported range.");
        }

        private static void ValidateDebrief(GameSaveHeader metadata, ActivityEvaluationState evaluation)
        {
            if (metadata.DebriefEvaluation != (evaluation != null))
                throw new InvalidDataException("The native save debrief metadata does not match its payload.");
        }

        private static async Task<GameSaveState> ReadSaveAsync(FileStream stream, CancellationToken cancellationToken)
        {
            long remaining = stream.Length - stream.Position;
            if (remaining > Array.MaxLength)
                throw new InvalidDataException("The native save payload exceeds the supported size.");

            int length = (int)remaining;
            byte[] buffer = ArrayPool<byte>.Shared.Rent(length);
            try
            {
                await stream.ReadExactlyAsync(buffer.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
                ReadOnlySpan<byte> model = buffer.AsSpan(0, length);
                GameSaveHeader header = HeaderModelHandler<GameSaveHeader>.ValidateModel(model, MaxMetadataLength);
                ValidateVersion(header);
                GameSaveState snapshot = DecodeSnapshot(model);
                ValidateGameTime(snapshot);
                ValidateDebrief(snapshot, snapshot.Evaluation);
                return snapshot;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static GameSaveState DecodeSnapshot(ReadOnlySpan<byte> bytes)
        {
            GameSaveState value = null;
            try
            {
                if (MemoryPackSerializer.Deserialize(bytes, ref value) != bytes.Length || value == null)
                    throw new InvalidDataException("The native save state is missing or has trailing data.");
            }
            catch (MemoryPackSerializationException error)
            {
                throw new InvalidDataException("The native save state could not be decoded.", error);
            }
            return value;
        }

        internal static Task PublishTimelineLinkAsync(string savePath, Guid recoverySessionId, CancellationToken cancellationToken)
        {
            if (recoverySessionId == Guid.Empty)
                throw new ArgumentException("A timeline link requires a recovery session ID.", nameof(recoverySessionId));

            byte[] payload = new byte[TimelineSignature.Length + GuidSize];
            TimelineSignature.CopyTo(payload);
            recoverySessionId.TryWriteBytes(payload.AsSpan(TimelineSignature.Length));
            return PublishFileAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), (stream, token) => stream.WriteAsync(payload, token), cancellationToken);
        }

        internal static Task PublishMarkerTimelineLinkAsync(string savePath, Guid sessionId, Guid checkpointId, ReadOnlyMemory<byte> digest, CancellationToken cancellationToken)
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

        internal static async Task<(Guid SessionId, Guid CheckpointId, byte[] Digest)> ReadTimelineLinkAsync(string path, CancellationToken cancellationToken)
        {
            int legacyLength = TimelineSignature.Length + GuidSize;
            int markerLength = MarkerTimelineSignature.Length + 2 * GuidSize + SHA256.HashSizeInBytes;
            byte[] payload = await FileStreamOperations.ReadAsync(path, FileShare.Read, 0, FileOptions.Asynchronous, async (stream, token) =>
            {
                long length = stream.Length;
                if (length != legacyLength && length != markerLength)
                    throw new InvalidDataException("Unexpected save timeline link length.");
                byte[] bytes = new byte[(int)length];
                await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                return bytes;
            }, cancellationToken).ConfigureAwait(false);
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

        internal static async Task<(Guid SessionId, Guid CheckpointId, GameSaveState Snapshot)> ReadMarkerCheckpointAsync(string savePath, CancellationToken cancellationToken)
        {
            (Guid sessionId, Guid checkpointId, byte[] digest) = await ReadTimelineLinkAsync(
                Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), cancellationToken).ConfigureAwait(false);
            if (checkpointId == Guid.Empty)
                throw new InvalidDataException("The save has no marker binding.");
            return await FileStreamOperations.ReadAsync(savePath, FileShare.Read, 4096, FileOptions.Asynchronous, async (stream, token) =>
            {
                byte[] observed = await SHA256.HashDataAsync(stream, token).ConfigureAwait(false);
                if (!observed.AsSpan().SequenceEqual(digest))
                    throw new InvalidDataException("The save bytes do not match the journal marker binding.");
                stream.Position = 0;
                GameSaveState state = await ReadSaveAsync(stream, token).ConfigureAwait(false);

                return state.Simulator == null
                    ? throw new InvalidDataException("The marker binding does not identify a valid native checkpoint.")
                    : (sessionId, checkpointId, state);
            }, cancellationToken).ConfigureAwait(false);
        }

        private static Task PublishFileAsync(string path, Func<FileStream, CancellationToken, ValueTask> write, CancellationToken cancellationToken) =>
            FileStreamOperations.PublishWithDiskFlushAsync(path, FileAccess.ReadWrite, overwrite: false, write, cancellationToken);
    }
}