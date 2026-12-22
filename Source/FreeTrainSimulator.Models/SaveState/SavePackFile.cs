using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Handler;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Packages a manual save and its same-stem companions in a flat ZIP archive.</summary>
    public static partial class SavePackFile
    {
        private static readonly SearchValues<char> searchChars = SearchValues.Create("<>:\"/\\|?*");
        private const int EntryLimit = 64;
        private const long ExpandedSizeLimit = 2L * 1024 * 1024 * 1024;
        private const long ArchiveSizeLimit = ExpandedSizeLimit + 16 * 1024 * 1024;
        private const int DirectoryEndBytes = 22;
        private const int DirectoryEntryBytes = 46;

        public static Task ExportAsync(string packPath, string savePath, CancellationToken cancellationToken) =>
            ExportAsync(packPath, savePath, null, cancellationToken);

        public static async Task ExportAsync(string packPath, string savePath, string journalReplayPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.GetFullPath(packPath);
            string source = Path.GetFullPath(savePath);
            if (string.Equals(destination, source, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The save pack cannot replace the source save.", nameof(packPath));

            string temporary = Path.Combine(Path.GetDirectoryName(destination), $"{Guid.NewGuid():N}{FileNameExtensions.SavePackFile}.tmp");
            bool created = false;
            try
            {
                FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
                created = true;
                await using (stream.ConfigureAwait(false))
                {
                    ZipArchive archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
                    await using (archive.ConfigureAwait(false))
                    {
                        await archive.CreateEntryFromFileAsync(source, Path.GetFileName(source), cancellationToken).ConfigureAwait(false);
                        foreach (string companion in Directory.EnumerateFiles(Path.GetDirectoryName(source), Path.GetFileNameWithoutExtension(source) + ".*"))
                        {
                            if (!HasExtension(companion, FileNameExtensions.JournalReplayFile)
                                && (IsSaveAssociationName(companion) || IsSaveMedia(companion))
                                && string.Equals(Path.GetFileNameWithoutExtension(companion), Path.GetFileNameWithoutExtension(source), StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, source, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, destination, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, temporary, StringComparison.OrdinalIgnoreCase))
                                await archive.CreateEntryFromFileAsync(companion, Path.GetFileName(companion), cancellationToken).ConfigureAwait(false);
                        }
                        if (journalReplayPath != null)
                            await archive.CreateEntryFromFileAsync(journalReplayPath, Path.GetFileName(Path.ChangeExtension(source, FileNameExtensions.JournalReplayFile)), cancellationToken).ConfigureAwait(false);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                ZipArchive completed = await OpenBoundedArchiveAsync(temporary, cancellationToken).ConfigureAwait(false);
                await using (completed.ConfigureAwait(false))
                {
                    ValidateEntries(completed, cancellationToken);
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, destination, overwrite: true);
                created = false;
            }
            finally
            {
                if (created)
                {
                    DeleteTemporaryFile(temporary);
                }
            }
        }

        /// <summary>Imports complete files one at a time; cancellation does not roll back completed entries.</summary>
        public static Task ImportAsync(string packPath, string destinationFolder, CancellationToken cancellationToken) =>
            ImportAsync(packPath, destinationFolder, null, null, cancellationToken);

        public static async Task ImportAsync(string packPath, string destinationFolder, string contentFolderName, string routeId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool mappedImport = contentFolderName != null;
            if (mappedImport != (routeId != null))
                throw new ArgumentException("Import requires both a destination content folder and route.");
            destinationFolder = Path.GetFullPath(destinationFolder);
            ZipArchive archive = await OpenBoundedArchiveAsync(packPath, cancellationToken).ConfigureAwait(false);
            await using (archive.ConfigureAwait(false))
            {
                ValidateEntries(archive, cancellationToken);
                Dictionary<string, string> importedSaves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                HashSet<string> packagedSaves = archive.Entries.Where(entry => HasExtension(entry, FileNameExtensions.SaveFile))
                    .Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    if (HasExtension(entry, FileNameExtensions.SaveFile) || ((IsSaveAssociation(entry) || IsSaveMedia(entry.Name))
                        && packagedSaves.Contains(Path.ChangeExtension(entry.Name, FileNameExtensions.SaveFile))))
                    {
                        Stream source = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                        await source.DisposeAsync().ConfigureAwait(false);
                    }
                }
                foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => HasExtension(entry, FileNameExtensions.SaveFile)))
                {
                    string stem = Path.GetFileNameWithoutExtension(entry.Name);
                    string destination = Path.Combine(destinationFolder, mappedImport
                        ? $"{stem[..Math.Min(stem.Length, 180)]} {Guid.NewGuid():N}{FileNameExtensions.SaveFile}" : entry.Name);
                    await ExtractEntryAsync(entry, destination, contentFolderName, routeId, cancellationToken).ConfigureAwait(false);
                    importedSaves.Add(entry.Name, destination);
                }

                foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => !HasExtension(entry, FileNameExtensions.SaveFile)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string saveName = Path.ChangeExtension(entry.Name, FileNameExtensions.SaveFile);
                    if ((IsSaveAssociation(entry) || IsSaveMedia(entry.Name)) && importedSaves.TryGetValue(saveName, out string savePath))
                    {
                        string destination = mappedImport ? Path.ChangeExtension(savePath, Path.GetExtension(entry.Name)) : Path.Combine(destinationFolder, entry.Name);
                        await ExtractEntryAsync(entry, destination, null, null, cancellationToken).ConfigureAwait(false);
                    }
                    else if (IsSaveAssociation(entry))
                        LogUnmatchedReplayAssociation(ApplicationSession.GetLogger(typeof(SavePackFile)), entry.Name);
                    else
                        LogIgnoredSavePackFile(ApplicationSession.GetLogger(typeof(SavePackFile)), entry.Name);
                }
            }
        }

        private static async Task<ZipArchive> OpenBoundedArchiveAsync(string path, CancellationToken cancellationToken)
        {
            FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            try
            {
                if (stream.Length > ArchiveSizeLimit)
                    throw new InvalidDataException("The save pack exceeds the archive size limit.");
                ValidateDirectoryBounds(stream, cancellationToken);
                return await ZipArchive.CreateAsync(stream, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await stream.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        private static void ValidateDirectoryBounds(FileStream stream, CancellationToken cancellationToken)
        {
            // Bound the central directory before ZipArchive builds its in-memory entry collection.
            byte[] tail = new byte[(int)Math.Min(stream.Length, DirectoryEndBytes + ushort.MaxValue)];
            stream.Position = stream.Length - tail.Length;
            stream.ReadExactly(tail);
            int endOffset = tail.AsSpan().LastIndexOf("PK\u0005\u0006"u8);
            if (endOffset < 0 || tail.Length - endOffset < DirectoryEndBytes)
                throw new InvalidDataException("The save pack is missing its ZIP directory footer.");
            ReadOnlySpan<byte> end = tail.AsSpan(endOffset);
            long footerOffset = stream.Length - end.Length;
            long count = BinaryPrimitives.ReadUInt16LittleEndian(end[10..]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(end[12..]);
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(end[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(end[4..]) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end[8..]) != count
                || DirectoryEndBytes + BinaryPrimitives.ReadUInt16LittleEndian(end[20..]) != end.Length)
                throw new InvalidDataException("The save pack ZIP directory is unsupported or exceeds its entry limit.");

            if (footerOffset >= 20 && size + offset != footerOffset)
            {
                Span<byte> locator = stackalloc byte[20];
                stream.Position = footerOffset - locator.Length;
                stream.ReadExactly(locator);
                if (locator[..4].SequenceEqual("PK\u0006\u0007"u8))
                {
                    Span<byte> zip64 = stackalloc byte[56];
                    long zip64Offset = BinaryPrimitives.ReadInt64LittleEndian(locator[8..]);
                    if (zip64Offset < 0 || zip64Offset > footerOffset - locator.Length - zip64.Length
                        || BinaryPrimitives.ReadUInt32LittleEndian(locator[4..]) != 0 || BinaryPrimitives.ReadUInt32LittleEndian(locator[16..]) != 1)
                        throw new InvalidDataException("Invalid ZIP64 save pack locator.");
                    stream.Position = zip64Offset;
                    stream.ReadExactly(zip64);
                    long zip64Count = BinaryPrimitives.ReadInt64LittleEndian(zip64[32..]);
                    long zip64Size = BinaryPrimitives.ReadInt64LittleEndian(zip64[40..]);
                    long zip64Directory = BinaryPrimitives.ReadInt64LittleEndian(zip64[48..]);
                    if (!zip64[..4].SequenceEqual("PK\u0006\u0006"u8)
                        || BinaryPrimitives.ReadInt64LittleEndian(zip64[4..]) != footerOffset - locator.Length - zip64Offset - 12
                        || BinaryPrimitives.ReadUInt64LittleEndian(zip64[16..]) != 0
                        || BinaryPrimitives.ReadInt64LittleEndian(zip64[24..]) != zip64Count
                        || (count != ushort.MaxValue && count != zip64Count) || (size != uint.MaxValue && size != zip64Size)
                        || (offset != uint.MaxValue && offset != zip64Directory))
                        throw new InvalidDataException("Invalid or conflicting ZIP64 save pack directory.");
                    (count, size, offset, footerOffset) = (zip64Count, zip64Size, zip64Directory, zip64Offset);
                }
            }
            if (count is <= 0 or > EntryLimit || offset < 0 || offset > footerOffset || size != footerOffset - offset)
                throw new InvalidDataException("The save pack ZIP directory is unsupported or exceeds its entry limit.");

            stream.Position = offset;
            long directoryEnd = offset + size;
            Span<byte> header = stackalloc byte[DirectoryEntryBytes];
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (directoryEnd - stream.Position < header.Length)
                    throw new InvalidDataException("The save pack ZIP directory is truncated.");
                stream.ReadExactly(header);
                if (!header[..4].SequenceEqual("PK\u0001\u0002"u8))
                    throw new InvalidDataException("The save pack ZIP directory is invalid.");
                stream.Position += BinaryPrimitives.ReadUInt16LittleEndian(header[28..])
                    + BinaryPrimitives.ReadUInt16LittleEndian(header[30..]) + BinaryPrimitives.ReadUInt16LittleEndian(header[32..]);
            }
            if (stream.Position != directoryEnd)
                throw new InvalidDataException("The save pack ZIP directory does not match its declared entry count.");
            stream.Position = 0;
        }

        private static void ValidateEntries(ZipArchive archive, CancellationToken cancellationToken)
        {
            if (archive.Entries.Count > EntryLimit)
                throw new InvalidDataException("The save pack contains too many files.");

            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long remainingBytes = ExpandedSizeLimit;
            bool containsSnapshot = false;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = entry.FullName;
                string deviceName = name.Split('.', 2)[0].TrimEnd(' ').ToUpperInvariant();
                if (name.Length is 0 or > 255 || name.EndsWith('.') || name.EndsWith(' ') || name.AsSpan().ContainsAny(searchChars) || name.Any(char.IsControl)
                    || deviceName is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" || (deviceName.Length == 4 && (deviceName.StartsWith("COM", StringComparison.Ordinal) 
                    || deviceName.StartsWith("LPT", StringComparison.Ordinal)) && "123456789\u00b9\u00b2\u00b3".Contains(deviceName[3], StringComparison.Ordinal))
                    || !names.Add(name))
                    throw new InvalidDataException($"The save pack contains an invalid or duplicate filename: '{name}'.");
                if (entry.Length < 0 || entry.Length > remainingBytes)
                    throw new InvalidDataException("The save pack exceeds the expanded size limit.");
                remainingBytes -= entry.Length;
                containsSnapshot |= HasExtension(name, FileNameExtensions.SaveFile);
            }
            if (!containsSnapshot)
                throw new InvalidDataException("The save pack does not contain a snapshot.");
        }

        private static async Task ExtractEntryAsync(ZipArchiveEntry entry, string destination, string contentFolderName, string routeId, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string temporary = Path.Combine(Path.GetDirectoryName(destination), $"{Guid.NewGuid():N}.tmp");
            bool created = false;
            try
            {
                Stream source = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
                    created = true;
                    await using (output.ConfigureAwait(false))
                    {
                        await CopyEntryAsync(source, output, entry.Length, entry.Crc32, cancellationToken).ConfigureAwait(false);
                    }
                }

                File.SetLastWriteTimeUtc(temporary, entry.LastWriteTime.UtcDateTime);
                cancellationToken.ThrowIfCancellationRequested();
                if (contentFolderName != null)
                {
                    GameSaveHeader header = await GameSaveModelHandler.ReadHeaderAsync(temporary, cancellationToken).ConfigureAwait(false);
                    if (header == null || !string.Equals(header.Route, routeId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Save '{entry.Name}' does not belong to route '{routeId}'.");
                    if (header.MultiplayerGame)
                        throw new InvalidDataException("Multiplayer saves cannot be mapped to another content folder. Import this pack without changing its folder association.");

                    await ImportedSaveFolder.PublishAsync(destination, routeId, contentFolderName, cancellationToken).ConfigureAwait(false);
                    try
                    {
                        File.Move(temporary, destination, overwrite: false);
                    }
                    catch (IOException)
                    {
                        DeleteTemporaryFile(Path.ChangeExtension(destination, ImportedSaveFolder.Extension));
                        throw;
                    }
                }
                else
                {
                    if (HasExtension(entry, FileNameExtensions.SaveFile) && File.Exists(Path.ChangeExtension(destination, ImportedSaveFolder.Extension)))
                        throw new InvalidDataException("A locally mapped save already uses this filename. Move or delete that copy before importing without a mapping.");
                    File.Move(temporary, destination, overwrite: true);
                }
                created = false;
                if (contentFolderName == null && HasExtension(entry, FileNameExtensions.SaveFile))
                {
                    DeleteReplacedAssociation(destination, FileNameExtensions.TimelineFile);
                    DeleteReplacedAssociation(destination, FileNameExtensions.JournalReplayFile);
                    DeleteReplacedAssociation(destination, FileNameExtensions.ReplayFile);
                }
            }
            finally
            {
                if (created)
                    DeleteTemporaryFile(temporary);
            }
        }

        private static async Task CopyEntryAsync(Stream source, FileStream output, long remaining, uint expectedCrc, CancellationToken cancellationToken)
        {
            Crc32 checksum = new Crc32();
            byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                while (remaining > 0)
                {
                    int count = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), cancellationToken).ConfigureAwait(false);
                    if (count == 0)
                        throw new InvalidDataException("A save pack entry is shorter than declared.");
                    checksum.Append(buffer.AsSpan(0, count));
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    remaining -= count;
                }
                if (await source.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false) != 0)
                    throw new InvalidDataException("A save pack entry is longer than declared.");
                if (checksum.GetCurrentHashAsUInt32() != expectedCrc)
                    throw new InvalidDataException("A save pack entry failed its checksum check.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private static void DeleteTemporaryFile(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogTemporaryFileCleanupFailure(ApplicationSession.GetLogger(typeof(SavePackFile)), path, error.Message);
            }
        }

        private static bool IsSaveAssociation(ZipArchiveEntry entry) => IsSaveAssociationName(entry.Name);

        private static bool IsSaveAssociationName(string path) => HasExtension(path, FileNameExtensions.TimelineFile) || HasExtension(path, FileNameExtensions.JournalReplayFile) || HasExtension(path, FileNameExtensions.ReplayFile);

        private static bool IsSaveMedia(string path) => HasExtension(path, FileNameExtensions.ImageFile) || HasExtension(path, FileNameExtensions.TextReport);

        private static void DeleteReplacedAssociation(string savePath, string extension)
        {
            string path = Path.ChangeExtension(savePath, extension);
            try
            {
                File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogPreviousReplayRemovalFailure(ApplicationSession.GetLogger(typeof(SavePackFile)), path, error.Message);
            }
        }

        private static bool HasExtension(ZipArchiveEntry entry, string extension) => HasExtension(entry.Name, extension);

        private static bool HasExtension(string path, string extension) => string.Equals(Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase);

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Ignoring unsupported or unrelated save-pack file: '{EntryName}'.")]
        private static partial void LogIgnoredSavePackFile(ILogger logger, string entryName);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Ignoring replay association without a matching save: '{EntryName}'.")]
        private static partial void LogUnmatchedReplayAssociation(ILogger logger, string entryName);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not clean up temporary save-pack file '{Path}': {ErrorMessage}")]
        private static partial void LogTemporaryFileCleanupFailure(ILogger logger, string path, string errorMessage);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The snapshot was imported, but its previous replay association '{Path}' could not be removed: {ErrorMessage}")]
        private static partial void LogPreviousReplayRemovalFailure(ILogger logger, string path, string errorMessage);
    }
}