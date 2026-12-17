using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Private copy of the exact frames accepted by the journal scanner.</summary>
    internal sealed class JournalPlaybackSpool : IDisposable
    {
        private readonly FileStream stream = new FileStream(Path.Combine(Path.GetTempPath(), $"fts-playback-{Guid.NewGuid():N}.tmp"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
        private readonly byte[] frame = new byte[JournalFile.PlaybackFrameBufferSize];
        private readonly byte[] clocks = new byte[2 * sizeof(double)];

        internal long Position => stream.Position;

        internal async ValueTask AppendAsync(double previousClock, double? previousRouteClock, ReadOnlyMemory<byte> verifiedFrame, CancellationToken cancellationToken)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(clocks, previousClock);
            BinaryPrimitives.WriteDoubleLittleEndian(clocks.AsSpan(sizeof(double)), previousRouteClock ?? double.NaN);
            await stream.WriteAsync(clocks, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(verifiedFrame, cancellationToken).ConfigureAwait(false);
        }

        internal Task SealAsync(CancellationToken cancellationToken) => stream.FlushAsync(cancellationToken);

        internal async Task<(JournalBatch Batch, long NextOffset)> ReadAsync(long offset, bool recordsSteps, CancellationToken cancellationToken)
        {
            // Even pages already in the OS cache should not be decoded on the simulator update thread.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            stream.Position = offset;
            await stream.ReadExactlyAsync(clocks, cancellationToken).ConfigureAwait(false);
            double routeClock = BinaryPrimitives.ReadDoubleLittleEndian(clocks.AsSpan(sizeof(double)));
            JournalBatch batch = await JournalFile.ReadPlaybackBatchAsync(stream, frame, BinaryPrimitives.ReadDoubleLittleEndian(clocks),
                double.IsNaN(routeClock) ? null : routeClock, recordsSteps, cancellationToken).ConfigureAwait(false);
            return (batch, stream.Position);
        }

        public void Dispose() => stream.Dispose();
    }
}