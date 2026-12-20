using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

namespace Orts.ActivityRunner.Processes
{
    internal static class LoadingProgressCacheFile
    {
        internal static async ValueTask<LoadingProgressCacheEntry> ReadAsync(string filePath, string key, int sampleCount, CancellationToken cancellationToken)
        {
            if (!File.Exists(filePath))
                return null;

            try
            {
                using (FileStream stream = File.OpenRead(filePath))
                {
                    LoadingProgressCacheEntry entry = await MemoryPackSerializer.DeserializeAsync<LoadingProgressCacheEntry>(stream, null, cancellationToken).ConfigureAwait(false);
                    if (entry == null || !string.Equals(entry.DataKey, key, StringComparison.Ordinal) || entry.Samples.IsDefault || entry.Samples.Length != sampleCount)
                        throw new InvalidDataException("Loading progress cache does not match the requested key and sample count.");
                    return entry;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or MemoryPackSerializationException)
            {
                Trace.TraceWarning("Unable to read loading progress cache '{0}': {1}", filePath, error.Message);
                return null;
            }
        }

        internal static async ValueTask WriteAsync(string filePath, LoadingProgressCacheEntry entry, CancellationToken cancellationToken)
        {
            try
            {
                using (FileStream stream = File.Create(filePath))
                {
                    await MemoryPackSerializer.SerializeAsync(stream, entry, null, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or MemoryPackSerializationException)
            {
                Trace.TraceWarning("Unable to write loading progress cache '{0}': {1}", filePath, error.Message);
            }
        }
    }
}