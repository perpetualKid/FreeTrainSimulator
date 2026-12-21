using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.IO;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Recovery
{
    /// <summary>Frames a baseline's optional display metadata separately from its snapshot.</summary>
    public static partial class RecoveryBaselineHeaderCodec
    {
        private static readonly byte[] signature = "FTSBASE4"u8.ToArray();
        private static readonly byte[] replayOnlySignature = "FTSBASE5"u8.ToArray();
        private const int MaxBytes = 8 * 1024;
        private const int MaxNameLength = 256;

        /// <summary>Encodes a prefix for a root baseline, including its session display metadata.</summary>
        public static byte[] Encode(Guid sessionId, ProfileSelectionsModel selections, string profileName, string routeName, string pathName, string consistName) =>
            Encode(sessionId, selections, profileName, routeName, pathName, consistName, false);

        /// <summary>Encodes a root prefix, optionally marking it as available for replay but not crash recovery.</summary>
        public static byte[] Encode(Guid sessionId, ProfileSelectionsModel selections, string profileName, string routeName, string pathName, string consistName, bool replayOnly) =>
            Encode(sessionId, selections, profileName, routeName, pathName, consistName, replayOnly, null);

        /// <summary>Encodes a root prefix with the driving session that owns the journal.</summary>
        public static byte[] Encode(Guid sessionId, ProfileSelectionsModel selections, string profileName, string routeName, string pathName, string consistName, bool replayOnly,
            DrivingSessionMetadata drivingSession)
        {
            ArgumentNullException.ThrowIfNull(selections);
            
            RecoveryBaselineHeader header = new RecoveryBaselineHeader
            {
                SessionId = sessionId,
                Mode = selections.ActivityType,
                Summary = new RecoverySummary
                {
                    ContentFolderName = DisplayName(null, selections.FolderName),
                    RouteName = DisplayName(routeName, selections.RouteId),
                    PathName = DisplayName(pathName, selections.ActivityType == ActivityType.Activity ? selections.ActivityId : selections.PathId),
                    ConsistName = DisplayName(consistName, selections.WagonSetId),
                    StartTime = selections.StartTime,
                    Season = selections.Season,
                    Weather = selections.Weather,
                    ProfileName = ValidName(profileName) ? profileName : null,
                    DrivingSession = drivingSession,
                },
            };
            byte[] metadata = MemoryPackSerializer.Serialize(header);
            
            return metadata.Length > MaxBytes
                ? throw new InvalidDataException("Recovery baseline header exceeds the supported size.")
                : Frame(metadata, replayOnly);
        }

        /// <summary>Encodes a successor baseline prefix without duplicating the root's display metadata.</summary>
        public static byte[] EncodeWithoutSummary() => Frame(ReadOnlySpan<byte>.Empty, false);

        private static byte[] Frame(ReadOnlySpan<byte> metadata, bool replayOnly)
        {
            byte[] prefix = new byte[signature.Length + sizeof(int) + metadata.Length];
            (replayOnly ? replayOnlySignature : signature).CopyTo(prefix, 0);
            BinaryPrimitives.WriteInt32LittleEndian(prefix.AsSpan(signature.Length), metadata.Length);
            metadata.CopyTo(prefix.AsSpan(signature.Length + sizeof(int)));
            return prefix;
        }

        private static async Task<int> ReadLengthAsync(FileStream stream, CancellationToken cancellationToken)
        {
            byte[] prefix = new byte[signature.Length + sizeof(int)];
            await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);

            return ReadLength(prefix, stream.Length - stream.Position);
        }

        /// <summary>Validates the fixed prefix and reports whether the baseline is replay-only, without advancing the stream.</summary>
        public static bool ReadReplayOnly(FileStream stream)
        {
            ArgumentNullException.ThrowIfNull(stream);
            Span<byte> prefix = stackalloc byte[signature.Length + sizeof(int)];
            long start = stream.Position;
            try
            {
                stream.ReadExactly(prefix);
            }
            finally
            {
                stream.Position = start;
            }
            long remainingBytes = stream.Length - start - prefix.Length;
            int metadataLength = ReadLength(prefix, remainingBytes);
            if (remainingBytes - metadataLength <= SHA256.HashSizeInBytes)
                throw new InvalidDataException("Recovery baseline has no snapshot payload and checksum.");
            return prefix[..signature.Length].SequenceEqual(replayOnlySignature);
        }

        private static int ReadLength(ReadOnlySpan<byte> prefix, long remainingBytes)
        {
            if (!prefix[..signature.Length].SequenceEqual(signature) && !prefix[..signature.Length].SequenceEqual(replayOnlySignature))
                throw new InvalidDataException("Unknown recovery baseline format or version.");

            int length = BinaryPrimitives.ReadInt32LittleEndian(prefix[signature.Length..]);

            return length is < 0 or > MaxBytes || length > remainingBytes
                ? throw new InvalidDataException("Invalid recovery baseline header length.")
                : length;
        }

        /// <summary>Validates the framing and positions the stream at the independently checksummed snapshot.</summary>
        public static async Task SkipAsync(FileStream stream, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream);
            int length = await ReadLengthAsync(stream, cancellationToken).ConfigureAwait(false);
            _ = stream.Seek(length, SeekOrigin.Current);
        }

        internal static async Task<RecoverySummary> ReadAsync(string sessionFolder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = Path.Combine(sessionFolder, "0001.baseline");
            try
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException($"Unexpected reparse point at '{path}'.");
                // Disable read-ahead so browsing does not read into the snapshot.
                return await FileStreamOperations.ReadAsync(path, FileShare.Read | FileShare.Delete, 0, FileOptions.Asynchronous, async (stream, token) =>
                {
                    int length = await ReadLengthAsync(stream, token).ConfigureAwait(false);
                    if (length == 0)
                        return null;

                    byte[] bytes = new byte[length];
                    await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
                    RecoverySummary summary = Decode(bytes, Path.GetFileName(sessionFolder));
                    token.ThrowIfCancellationRequested();
                    return summary;
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                LogReadSummaryFailure(ApplicationSession.GetLogger(typeof(RecoveryBaselineHeaderCodec)), path, error.Message);
                return null;
            }
        }

        private static bool ValidName(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= MaxNameLength;

        /// <summary>Reads only the bounded metadata prefix, including from a packaged baseline.</summary>
        public static async Task<RecoverySummary> ReadSummaryAsync(Stream stream, long length, Guid sessionId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(stream);

            byte[] prefix = new byte[signature.Length + sizeof(int)];
            await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
            int metadataLength = ReadLength(prefix, length - prefix.Length);
            if (metadataLength == 0)
                return null;
            byte[] bytes = new byte[metadataLength];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            return Decode(bytes, sessionId.ToString("N"));
        }

        private static RecoverySummary Decode(byte[] bytes, string folderName)
        {
            RecoveryBaselineHeader header = null;
            try
            {
                if (MemoryPackSerializer.Deserialize(bytes, ref header) != bytes.Length || header == null)
                    throw new InvalidDataException("Invalid recovery baseline metadata payload.");
            }
            catch (Exception error) when (error is MemoryPackSerializationException or ArgumentException)
            {
                throw new InvalidDataException("Invalid recovery baseline metadata payload.", error);
            }

            if (header.Mode is not (ActivityType.Explorer or ActivityType.ExploreActivity or ActivityType.Activity)
                || !Guid.TryParseExact(folderName, "N", out Guid sessionId) || sessionId == Guid.Empty || header.SessionId != sessionId)
                throw new InvalidDataException("Invalid recovery summary mode or session identity.");

            RecoverySummary summary = header.Summary;
            return summary == null || !ValidName(summary.ContentFolderName) || !ValidName(summary.RouteName) || !ValidName(summary.PathName) || !ValidName(summary.ConsistName)
                || !Enum.IsDefined(summary.Season) || !Enum.IsDefined(summary.Weather) || summary.StartTime.Ticks is < 0 or >= TimeSpan.TicksPerDay
                ? throw new InvalidDataException("Invalid recovery summary launch details.")
                : summary with { Mode = header.Mode, ProfileName = ValidName(summary.ProfileName) ? summary.ProfileName : null };
        }

        private static string DisplayName(string name, string identifier)
        {
            string value = (string.IsNullOrWhiteSpace(name) ? identifier : name).Trim();
            
            return value.Length <= MaxNameLength
                ? value
                : value[..(char.IsHighSurrogate(value[MaxNameLength - 1]) ? MaxNameLength - 1 : MaxNameLength)];
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not read command journal recovery summary '{Path}': {ErrorMessage}")]
        private static partial void LogReadSummaryFailure(ILogger logger, string path, string errorMessage);
    }
}