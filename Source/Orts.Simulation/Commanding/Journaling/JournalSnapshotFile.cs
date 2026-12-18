using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    internal static class JournalSnapshotFile
    {
        private const int MaxPayloadBytes = RecoveryCatalog.ContinueSnapshotPayloadLimit;

        internal static byte[] Freeze<T>(T recovery)
        {
            byte[] payload = MemoryPackSerializer.Serialize(recovery);
            return payload.Length is <= 0 or > MaxPayloadBytes
                ? throw new InvalidDataException("Recovery snapshot exceeds the supported size.")
                : payload;
        }

        internal static async Task PublishAsync(string path, ReadOnlyMemory<byte> prefix, byte[] payload, bool overwrite, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string temporary = path + $".{Guid.NewGuid():N}.tmp";
            bool created = false;
            try
            {
                FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
                await using (stream.ConfigureAwait(false))
                {
                    created = true;
                    await stream.WriteAsync(prefix, cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
                    await stream.WriteAsync(SHA256.HashData(payload), cancellationToken).ConfigureAwait(false);
                    await stream.FlushToDiskAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite);
                created = false;
            }
            finally
            {
                if (created)
                    File.Delete(temporary);
            }
        }

        internal static Task<T> ReadAsync<T>(string path, ReadOnlyMemory<byte> signature, CancellationToken cancellationToken) where T : class => ReadAsync<T>(path, signature, default, cancellationToken);

        internal static async Task<T> ReadAsync<T>(string path, ReadOnlyMemory<byte> signature, ReadOnlyMemory<byte> expectedHash, CancellationToken cancellationToken) where T : class
        {
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            await using (stream.ConfigureAwait(false))
            {
                byte[] actualSignature = new byte[signature.Length];
                await stream.ReadExactlyAsync(actualSignature, cancellationToken).ConfigureAwait(false);
                
                return !signature.Span.SequenceEqual(actualSignature)
                    ? throw new InvalidDataException("Unknown recovery snapshot format or version.")
                    : await ReadPayloadAsync<T>(stream, expectedHash, cancellationToken).ConfigureAwait(false);
            }
        }

        internal static Task<T> ReadPayloadAsync<T>(FileStream stream, CancellationToken cancellationToken) where T : class => ReadPayloadAsync<T>(stream, default, cancellationToken);

        private static async Task<T> ReadPayloadAsync<T>(FileStream stream, ReadOnlyMemory<byte> expectedHash, CancellationToken cancellationToken) where T : class
        {
            long length = stream.Length - stream.Position - SHA256.HashSizeInBytes;
            if (length is <= 0 or > MaxPayloadBytes)
                throw new InvalidDataException("Invalid recovery snapshot length.");

            byte[] payload = new byte[(int)length];
            byte[] hash = new byte[SHA256.HashSizeInBytes];
            await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
            await stream.ReadExactlyAsync(hash, cancellationToken).ConfigureAwait(false);
            
            if ((!expectedHash.IsEmpty && !expectedHash.Span.SequenceEqual(hash)) || !hash.AsSpan().SequenceEqual(SHA256.HashData(payload)))
                throw new InvalidDataException("Recovery snapshot checksum does not match.");
            try
            {
                T recovery = null;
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