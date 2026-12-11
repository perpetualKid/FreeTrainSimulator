using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace FreeTrainSimulator.Common
{
    public static class FileStreamExtensions
    {
        /// <summary>Flushes the stream buffer asynchronously, then requests a disk flush without blocking the caller.</summary>
        /// <remarks>Cancellation is checked before the disk flush starts. It cannot interrupt the disk flush once it starts.</remarks>
        public static async Task FlushToDiskAsync(this FileStream stream, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream, nameof(stream));

            await stream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            cancellationToken.ThrowIfCancellationRequested();
#pragma warning disable CA1849 // FlushAsync does not flush OS buffers to disk.
            stream.Flush(flushToDisk: true);
#pragma warning restore CA1849
        }
    }
}