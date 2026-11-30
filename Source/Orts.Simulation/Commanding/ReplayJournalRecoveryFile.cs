using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable]
    internal sealed partial class ReplayJournalRecovery
    {
        /// <summary>Gets the committed journal boundary associated with the snapshot.</summary>
        public ReplayJournalCheckpoint Checkpoint { get; }
        /// <summary>Gets the route identity in the caller's initialized native content context.</summary>
        public string RouteHierarchy { get; }
        /// <summary>Gets the native restore path name.</summary>
        public string PathName { get; }
        /// <summary>Gets the native restore starting location.</summary>
        public WorldLocation InitialLocation { get; }
        /// <summary>Gets the simulator snapshot at the checkpoint boundary.</summary>
        public SimulatorSaveState Snapshot { get; }

        public ReplayJournalRecovery(ReplayJournalCheckpoint checkpoint, string routeHierarchy, string pathName, WorldLocation initialLocation, SimulatorSaveState snapshot)
        {
            ArgumentNullException.ThrowIfNull(checkpoint);
            ArgumentException.ThrowIfNullOrWhiteSpace(routeHierarchy);
            if (snapshot == null || snapshot.ClockTime != checkpoint.ClockTime)
                throw new ArgumentException("Recovery snapshot and checkpoint clocks do not match.");
            Checkpoint = checkpoint;
            RouteHierarchy = routeHierarchy;
            PathName = pathName;
            InitialLocation = initialLocation;
            Snapshot = snapshot;
        }
    }

    internal static class ReplayJournalRecoveryFile
    {
        private static ReadOnlySpan<byte> Signature => "FTSREC01"u8;
        private const int MaxPayloadBytes = 64 * 1024 * 1024;

        internal static string ResolvePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return !string.Equals(Path.GetExtension(fullPath), ".recovery", StringComparison.OrdinalIgnoreCase)
                ? throw new ArgumentException("Use a .recovery destination for a journal checkpoint.", nameof(path))
                : fullPath;
        }

        internal static byte[] Freeze(ReplayJournalRecovery recovery)
        {
            byte[] payload = MemoryPackSerializer.Serialize(recovery);
            return payload.Length is <= 0 or > MaxPayloadBytes
                ? throw new InvalidDataException("Recovery snapshot exceeds the supported size.")
                : payload;
        }

        internal static async Task PublishAsync(string path, byte[] payload, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string temporary = path + $".{Guid.NewGuid():N}.tmp";
            bool created = false;
            try
            {
                await using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    created = true;
                    await stream.WriteAsync(Signature.ToArray(), cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(SHA256.HashData(payload), cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                    cancellationToken.ThrowIfCancellationRequested();
                    stream.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
                created = false;
            }
            finally
            {
                if (created)
                    File.Delete(temporary);
            }
        }

        internal static async Task<ReplayJournalRecovery> ReadAsync(string path, CancellationToken cancellationToken)
        {
            await using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous))
            {
                long length = stream.Length - Signature.Length - SHA256.HashSizeInBytes;
                if (length is <= 0 or > MaxPayloadBytes)
                    throw new InvalidDataException("Invalid recovery snapshot length.");
                byte[] signature = new byte[Signature.Length];
                await stream.ReadExactlyAsync(signature, cancellationToken).ConfigureAwait(false);
                if (!Signature.SequenceEqual(signature))
                    throw new InvalidDataException("Unknown recovery snapshot format or version.");

                byte[] payload = new byte[(int)length];
                byte[] hash = new byte[SHA256.HashSizeInBytes];
                await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
                await stream.ReadExactlyAsync(hash, cancellationToken).ConfigureAwait(false);
                if (!hash.AsSpan().SequenceEqual(SHA256.HashData(payload)))
                    throw new InvalidDataException("Recovery snapshot checksum does not match.");
                try
                {
                    ReplayJournalRecovery recovery = null;
                    return MemoryPackSerializer.Deserialize(payload, ref recovery) != payload.Length || recovery == null
                        ? throw new InvalidDataException("Invalid recovery snapshot payload.")
                        : recovery;
                }
                catch (Exception error) when (error is MemoryPackSerializationException or ArgumentException)
                {
                    throw new InvalidDataException("Invalid recovery snapshot payload.", error);
                }
            }
        }
    }
}