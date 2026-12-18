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
        private readonly byte[] frameContext = new byte[2 * sizeof(double) + sizeof(byte)];

        internal long Position => stream.Position;

        internal async ValueTask AppendAsync(double previousClock, double? previousRouteClock, bool capturesSlipperyTrackDraws,
            ReadOnlyMemory<byte> verifiedFrame, CancellationToken cancellationToken)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(frameContext, previousClock);
            BinaryPrimitives.WriteDoubleLittleEndian(frameContext.AsSpan(sizeof(double)), previousRouteClock ?? double.NaN);
            frameContext[^1] = capturesSlipperyTrackDraws ? (byte)1 : (byte)0;
            await stream.WriteAsync(frameContext, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(verifiedFrame, cancellationToken).ConfigureAwait(false);
        }

        internal Task SealAsync(CancellationToken cancellationToken) => stream.FlushAsync(cancellationToken);

        internal async Task<(JournalBatch Batch, long NextOffset)> ReadAsync(long offset, bool recordsSteps, CancellationToken cancellationToken)
        {
            // Even pages already in the OS cache should not be decoded on the simulator update thread.
            await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
            stream.Position = offset;
            await stream.ReadExactlyAsync(frameContext, cancellationToken).ConfigureAwait(false);
            double routeClock = BinaryPrimitives.ReadDoubleLittleEndian(frameContext.AsSpan(sizeof(double)));
            JournalBatch batch = await JournalFile.ReadPlaybackBatchAsync(stream, frame, BinaryPrimitives.ReadDoubleLittleEndian(frameContext),
                double.IsNaN(routeClock) ? null : routeClock, recordsSteps, cancellationToken).ConfigureAwait(false);
            return (batch with { CapturesSlipperyTrackDraws = frameContext[^1] != 0 }, stream.Position);
        }

        public void Dispose() => stream.Dispose();
    }
}