using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed partial class JournalFile
    {
        private static readonly byte[] ContinuationSignature = "FTSJROT1"u8.ToArray();

        private readonly int batchesPerFile;
        private long partNumber;
        private long firstBatchInPart = 1;
        private byte[] lastCommitChecksum;

        private static async ValueTask<bool> ReadContinuationSignatureAsync(FileStream source, byte[] buffer, CancellationToken cancellationToken)
        {
            if (source.Length < ContinuationSignature.Length)
                return false;
            await source.ReadExactlyAsync(buffer.AsMemory(0, ContinuationSignature.Length), cancellationToken).ConfigureAwait(false);
            if (buffer.AsSpan(0, ContinuationSignature.Length).SequenceEqual(ContinuationSignature))
                return true;
            source.Position = 0;
            return false;
        }

        internal static string ContinuationPath(string root, long part) => FormattableString.Invariant($"{root}.{part:D19}.part");

        internal static bool HasLaterContinuation(string root, long part)
        {
            string path = Path.GetFullPath(root);
            string prefix = Path.GetFileName(path) + ".";
            foreach (string candidate in Directory.EnumerateFiles(Path.GetDirectoryName(path), prefix + "*.part"))
            {
                ReadOnlySpan<char> name = Path.GetFileName(candidate.AsSpan());
                if (name.Length == prefix.Length + 19 + ".part".Length
                    && long.TryParse(name.Slice(prefix.Length, 19), NumberStyles.None, CultureInfo.InvariantCulture, out long index) && index > part)
                    return true;
            }
            return false;
        }

        private static FileStream OpenPart(string path, FileMode mode, FileAccess access, FileShare share) =>
            new FileStream(path, mode, access, share, 4096, FileOptions.Asynchronous | (access == FileAccess.Read ? FileOptions.SequentialScan : FileOptions.None));

        private static FileStream OpenContinuationIfPresent(string path)
        {
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("A journal continuation must not be a reparse point.");
                return OpenPart(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        private async Task PublishContinuationAsync(CancellationToken cancellationToken)
        {
            long nextPart = partNumber + 1;
            string path = ContinuationPath(stream.Name, nextPart);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            JournalContinuationHeader header = new JournalContinuationHeader
            {
                SessionId = Header.SessionId,
                BaselineId = Header.BaselineId,
                PartNumber = nextPart,
                NextBatch = nextBatch,
                NextSequence = nextSequence,
                ClockTime = committedClock,
                PreviousChecksum = Convert.ToHexString(lastCommitChecksum),
            };
            byte[] payload = MemoryPackSerializer.Serialize(header);
            byte[] frame = new byte[FrameOverhead + payload.Length];
            payload.CopyTo(frame.AsSpan(FramePrefixBytes));
            SealFrame(frame, false);

            bool created = false;
            try
            {
                await using (FileStream destination = OpenPart(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    await destination.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
                    await destination.WriteAsync(pendingFrame, cancellationToken).ConfigureAwait(false);
                    await destination.FlushToDiskAsync(cancellationToken).ConfigureAwait(false);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path);
                created = false;
                partNumber = nextPart;
                firstBatchInPart = nextBatch;
                acknowledgedOffset = frame.Length + pendingFrame.Length;
            }
            finally
            {
                if (created)
                    File.Delete(temporary);
            }
        }
    }
}