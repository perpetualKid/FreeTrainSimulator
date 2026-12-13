using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.Persistence
{
    /// <summary>Publishes a new manual checkpoint and its optional timeline association.</summary>
    public static class GameSaveFile
    {
        private const int GuidSize = 16;
        private static ReadOnlySpan<byte> TimelineSignature => "FTSTL1"u8;

        /// <summary>Publishes an unchanged native save payload without replacing an existing checkpoint.</summary>
        public static Task PublishNewAsync(string path, GameSaveState snapshot, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            return PublishFileAsync(path, async (stream, token) =>
                await MemoryPackSerializer.SerializeAsync(stream, snapshot, null, token).ConfigureAwait(false), cancellationToken);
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

        internal static async Task<Guid> ReadTimelineLinkAsync(string path, CancellationToken cancellationToken)
        {
            byte[] payload = new byte[TimelineSignature.Length + GuidSize];
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 0, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                if (stream.Length != payload.Length)
                    throw new InvalidDataException("Unexpected save timeline link length.");
                await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            }
            if (!payload.AsSpan(0, TimelineSignature.Length).SequenceEqual(TimelineSignature))
                throw new InvalidDataException("Unknown save timeline link format.");

            Guid sessionId = new Guid(payload.AsSpan(TimelineSignature.Length));
            return sessionId != Guid.Empty ? sessionId : throw new InvalidDataException("Missing save timeline session ID.");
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
                FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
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