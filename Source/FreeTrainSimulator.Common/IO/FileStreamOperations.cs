using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Common.IO
{
    public static partial class FileStreamOperations
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not discard staged file '{FilePath}'.")]
        private static partial void LogStagedFileCleanupFailure(ILogger logger, string filePath, Exception exception);

        /// <summary>Runs the reader with one read-only file handle, disposed before the returned task completes.</summary>
        /// <remarks>The callback must finish using the stream before returning and must not pass ownership to its result.</remarks>
        public static async Task<T> ReadAsync<T>(string path, FileShare share, int bufferSize, FileOptions options, Func<FileStream, CancellationToken, Task<T>> read, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(read);

            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, share, bufferSize, options);
            await using (stream.ConfigureAwait(false))
            {
                return await read(stream, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Stages a buffered write beside the destination, then creates or replaces the destination.</summary>
        /// <remarks>The parent directory must exist. The callback must leave the stream open.</remarks>
        public static Task PublishOrReplaceAsync(string path, Func<FileStream, CancellationToken, ValueTask> write, CancellationToken cancellationToken) => 
            PublishOrReplaceAsync(path, FileAccess.Write, write, cancellationToken);

        /// <summary>Stages a buffered write with the requested access, then creates or replaces the destination.</summary>
        public static Task PublishOrReplaceAsync(string path, FileAccess access, Func<FileStream, CancellationToken, ValueTask> write, CancellationToken cancellationToken) =>
            PublishAsync(path, access, Publication.ReplaceExisting, false, write, cancellationToken);

        /// <summary>Stages a file beside the destination, requests a disk flush, then publishes it by moving it into place.</summary>
        /// <remarks>The parent directory must exist. The callback must leave the stream open. The disk flush does not make the rename durable.</remarks>
        public static Task PublishWithDiskFlushAsync(string path, FileAccess access, bool overwrite, Func<FileStream, CancellationToken, ValueTask> write, CancellationToken cancellationToken) =>
            PublishAsync(path, access, overwrite ? Publication.MoveWithOverwrite : Publication.CreateNew, flushToDisk: true, write, cancellationToken);

        private static async Task PublishAsync(string path, FileAccess access, Publication publication, bool flushToDisk, Func<FileStream, CancellationToken, ValueTask> write, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(write);
            cancellationToken.ThrowIfCancellationRequested();

            string destination = Path.GetFullPath(path);
            // Disk-flushed artifacts may have same-stem companion discovery. Do not expose the destination stem.
            string temporary = flushToDisk
                ? Path.Combine(Path.GetDirectoryName(destination), $".{Guid.NewGuid():N}.fts-staging.tmp")
                : $"{destination}.{Guid.NewGuid():N}.tmp";
            bool staged = false;
            try
            {
                FileStream stream = new FileStream(temporary, FileMode.CreateNew, access, FileShare.None, 4096, flushToDisk ? FileOptions.Asynchronous : FileOptions.None);
                await using (stream.ConfigureAwait(false))
                {
                    staged = true;
                    await write(stream, cancellationToken).ConfigureAwait(false);
                    if (flushToDisk)
                        await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
                    else
                        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                if (publication == Publication.ReplaceExisting)
                    PromoteByReplacement(temporary, destination);
                else
                    File.Move(temporary, destination, overwrite: publication == Publication.MoveWithOverwrite);
                staged = false;
            }
            finally
            {
                if (staged)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        LogStagedFileCleanupFailure(ApplicationSession.GetLogger(typeof(FileStreamOperations)), temporary, error);
                    }
                }
            }
        }

        private static void PromoteByReplacement(string temporary, string destination)
        {
            if (File.Exists(destination))
            {
                File.Replace(temporary, destination, null);
                return;
            }

            try
            {
                File.Move(temporary, destination);
            }
            catch (IOException) when (File.Exists(destination))
            {
                File.Replace(temporary, destination, null);
            }
        }

        private enum Publication
        {
            ReplaceExisting,
            CreateNew,
            MoveWithOverwrite,
        }
    }
}