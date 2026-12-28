using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.IO;

using MemoryPack;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>Reads the leading header members of a version-tolerant MemoryPack model without reading its remaining members.</summary>
    /// <typeparam name="THeader">A version-tolerant MemoryPack header that can be serialized in its default state.</typeparam>
    /// <remarks>The full model must serialize the header members first and in the same order as the header type.</remarks>
    internal static class HeaderModelHandler<THeader> where THeader : class, IMemoryPackable<THeader>, new()
    {
        private const int MaxMemberCount = 249;
        private static readonly Lazy<byte> headerMemberCount = new Lazy<byte>(DetermineHeaderMemberCount);

        private static byte DetermineHeaderMemberCount()
        {
            byte[] header = MemoryPackSerializer.Serialize(new THeader());
            
            return header.Length == 0 || header[0] == 0 || header[0] >= MaxMemberCount
                ? throw new InvalidOperationException($"The MemoryPack header type '{typeof(THeader)}' has an invalid member count.")
                : header[0];
        }

        internal static THeader ValidateModel(ReadOnlySpan<byte> model, int maxHeaderLength)
        {
            MemberTable table = ReadMemberTable(model, maxHeaderLength);
            if (table.DataLength != model.Length - table.Length)
                throw new InvalidDataException("The MemoryPack member table does not match the model length.");

            byte[] header = CreateHeaderBuffer(model, table);
            model.Slice(table.Length, table.HeaderDataLength).CopyTo(header.AsSpan(table.HeaderTableLength));
            return DecodeHeader(header);
        }

        /// <summary>Reads the header of a model file without buffering bytes beyond the header.</summary>
        internal static Task<THeader> ReadAsync(string path, int maxHeaderLength, CancellationToken cancellationToken) =>
            FileStreamOperations.ReadAsync(path, FileShare.Read, 1, FileOptions.Asynchronous, (stream, token) => ReadAsync(stream, maxHeaderLength, token), cancellationToken);

        internal static async Task ValidateStagedSizeAsync(FileStream stream, int maxHeaderLength, CancellationToken cancellationToken)
        {
            stream.Position = 0;
            byte[] tableBytes = await ReadTableAsync(stream, cancellationToken).ConfigureAwait(false);
            MemberTable table = ReadMemberTable(tableBytes, maxHeaderLength);
            if (table.DataLength != stream.Length - table.Length)
                throw new InvalidDataException("The MemoryPack member table does not match the model length.");
        }

        /// <summary>Reads the model's own member table and just the leading header members, starting at the count byte.</summary>
        internal static async Task<THeader> ReadAsync(Stream stream, int maxHeaderLength, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream);

            // Validate the header type before consuming any bytes from the stream.
            _ = headerMemberCount.Value;

            try
            {
                byte[] tableBytes = await ReadTableAsync(stream, cancellationToken).ConfigureAwait(false);
                MemberTable table = ReadMemberTable(tableBytes, maxHeaderLength);
                byte[] header = CreateHeaderBuffer(tableBytes, table);
                await stream.ReadExactlyAsync(header.AsMemory(table.HeaderTableLength), cancellationToken).ConfigureAwait(false);
                return DecodeHeader(header);
            }
            catch (EndOfStreamException error)
            {
                throw new InvalidDataException("The MemoryPack model header could not be decoded.", error);
            }
        }

        private static async Task<byte[]> ReadTableAsync(Stream stream, CancellationToken cancellationToken)
        {
            byte[] count = new byte[1];
            await stream.ReadExactlyAsync(count, cancellationToken).ConfigureAwait(false);
            int memberCount = count[0];
            if (memberCount <= 0 || memberCount > MaxMemberCount)
                throw new InvalidDataException("The MemoryPack member count is invalid.");

            byte[] table = new byte[1 + memberCount * 5];
            table[0] = count[0];
            int end = memberCount + 1;
            await stream.ReadExactlyAsync(table.AsMemory(1, memberCount), cancellationToken).ConfigureAwait(false);

            // Each remaining member needs at least one length byte. Read only the extra bytes
            // required by the generated non-negative Int32 varints, never any of the member data.
            int offset = 1;
            for (int i = 0; i < memberCount; i++)
            {
                int extra = table[offset] switch
                {
                    <= 127 => 0,
                    132 => 2, // MemoryPack Int16 length marker (-124)
                    130 => 4, // MemoryPack Int32 length marker (-126)
                    _ => throw new InvalidDataException("The MemoryPack member length marker is invalid."),
                };
                if (extra != 0)
                {
                    await stream.ReadExactlyAsync(table.AsMemory(end, extra), cancellationToken).ConfigureAwait(false);
                    end += extra;
                }
                offset += 1 + extra;
            }
            return table;
        }

        private static byte[] CreateHeaderBuffer(ReadOnlySpan<byte> bytes, MemberTable table)
        {
            byte[] header = new byte[table.HeaderTableLength + table.HeaderDataLength];
            bytes[..table.HeaderTableLength].CopyTo(header);
            header[0] = headerMemberCount.Value;
            return header;
        }

        private static THeader DecodeHeader(ReadOnlySpan<byte> header)
        {
            THeader value = null;
            try
            {
                return MemoryPackSerializer.Deserialize(header, ref value) != header.Length || value == null
                    ? throw new InvalidDataException("The MemoryPack model header is missing or has trailing data.")
                    : value;
            }
            catch (MemoryPackSerializationException error)
            {
                throw new InvalidDataException("The MemoryPack model header could not be decoded.", error);
            }
        }

        private static MemberTable ReadMemberTable(ReadOnlySpan<byte> bytes, int maxHeaderLength)
        {
            byte headerCount = headerMemberCount.Value;
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHeaderLength);

            MemoryPackReader reader = new MemoryPackReader(bytes, null);
            try
            {
                if (!reader.TryReadObjectHeader(out byte memberCount) || memberCount <= headerCount || memberCount > MaxMemberCount)
                    throw new InvalidDataException("The MemoryPack member count is invalid.");

                long dataLength = 0;
                long headerDataLength = 0;
                int headerTableLength = 0;
                for (int i = 0; i < memberCount; i++)
                {
                    if (reader.Remaining == 0 || reader.GetSpanReference(1) is > 127 and not (132 or 130))
                        throw new InvalidDataException("The MemoryPack member length marker is invalid.");
                    int length = reader.ReadVarIntInt32();
                    if (length < 0)
                        throw new InvalidDataException("A MemoryPack member length is negative.");
                    dataLength += length;
                    if (i == headerCount - 1)
                    {
                        headerDataLength = dataLength;
                        headerTableLength = reader.Consumed;
                    }
                }

                return headerTableLength + headerDataLength > maxHeaderLength
                    ? throw new InvalidDataException("The MemoryPack model header exceeds the byte limit.")
                    : new MemberTable
                {
                    Length = reader.Consumed,
                    DataLength = dataLength,
                    HeaderTableLength = headerTableLength,
                    HeaderDataLength = (int)headerDataLength,
                };
            }
            catch (Exception error) when (error is MemoryPackSerializationException or OverflowException)
            {
                throw new InvalidDataException("The MemoryPack member table could not be decoded.", error);
            }
            finally
            {
                reader.Dispose();
            }
        }

        private readonly record struct MemberTable
        {
            public int Length { get; init; }
            public long DataLength { get; init; }
            public int HeaderTableLength { get; init; }
            public int HeaderDataLength { get; init; }
        }
    }
}