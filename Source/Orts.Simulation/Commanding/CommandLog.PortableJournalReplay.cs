using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Shim;

using Orts.Simulation.Commanding.Journaling;

namespace Orts.Simulation.Commanding
{
    public sealed partial class CommandLog
    {
        private const long PortableBaselineLimit = 65L * 1024 * 1024;
        private const long PortableJournalLimit = 16L * 1024 * 1024;
        private const long PortableJournalTotalLimit = RecoveryCatalog.MaxRetainedPairs * PortableJournalLimit;

        public static async Task<string> ReadPortableCheckpointProfileAsync(string savePath, CancellationToken cancellationToken)
        {
            (Guid sessionId, bool marker) = await GameSaveStateExtensions.ReadTimelineLinkAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), cancellationToken).ConfigureAwait(false);
            if (!marker)
                throw new InvalidDataException("A portable replay requires an exact save binding.");

            string archivePath = Path.ChangeExtension(savePath, FileNameExtensions.JournalReplayFile);
            ZipArchive archive = await ZipFile.OpenReadAsync(archivePath, cancellationToken).ConfigureAwait(false);
            await using (archive.ConfigureAwait(false))
            {
                ZipArchiveEntry entry = archive.GetEntry("0001.baseline") ?? throw new InvalidDataException("A portable replay requires an origin baseline.");
                Stream stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using (stream.ConfigureAwait(false))
                {
                    RecoverySummary summary = await RecoveryBaselineHeaderCodec.ReadSummaryAsync(stream, entry.Length, sessionId, cancellationToken).ConfigureAwait(false);
                    return summary?.ProfileName;
                }
            }
        }

        /// <summary>Exports a save with its validated local or imported journal prefix through the bound marker.</summary>
        public static async Task ExportCheckpointSavePackAsync(string savePath, string packPath, string recoveryRoot, CancellationToken cancellationToken)
        {
            string timelinePath = Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile);
            string portablePath = Path.ChangeExtension(savePath, FileNameExtensions.JournalReplayFile);
            bool portable = File.Exists(portablePath);
            if (!portable && !File.Exists(timelinePath))
            {
                await SavePackFile.ExportAsync(packPath, savePath, cancellationToken).ConfigureAwait(false);
                return;
            }

            // Deny replacement of either input until the pack writer has finished reading both.
            using (FileStream saveLock = File.Open(savePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                using (FileStream timelineLock = File.Open(timelinePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    (Guid sessionId, bool marker) = await GameSaveStateExtensions.ReadTimelineLinkAsync(timelinePath, cancellationToken).ConfigureAwait(false);
                    if (!marker)
                    {
                        if (portable)
                            throw new InvalidDataException("A portable replay requires an exact save binding.");
                        await SavePackFile.ExportAsync(packPath, savePath, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    DirectoryInfo staging = Directory.CreateTempSubdirectory("fts-journal-export-");
                    try
                    {
                        string sourceRoot = recoveryRoot;
                        string folder;
                        if (portable)
                        {
                            sourceRoot = staging.FullName;
                            folder = staging.CreateSubdirectory(sessionId.ToString("N")).FullName;
                            await ExtractPortableJournalReplayAsync(portablePath, folder, cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            folder = RecoverySessionStorage.ResolveSessionFolder(sourceRoot, sessionId);
                            if (!Directory.Exists(folder))
                                throw new DirectoryNotFoundException("The recovery journal bound to this save is not available.");
                            sourceRoot = Path.GetDirectoryName(folder);
                        }

                        using (FileStream sessionLease = portable ? null : RecoverySessionLease.AcquireSessionReadLease(sourceRoot, sessionId))
                        {
                            ValidatedJournalPrefix prefix = await ReadBoundJournalMarkerAsync(savePath, sourceRoot, profileName: null, requireProfile: false, portable: portable, previousSaveLinks: null, export: true, cancellationToken).ConfigureAwait(false);
                            string archivePath = Path.Combine(staging.FullName, "prefix" + FileNameExtensions.JournalReplayFile);
                            ZipArchive archive = await ZipFile.OpenAsync(archivePath, ZipArchiveMode.Create, cancellationToken).ConfigureAwait(false);
                            await using (archive.ConfigureAwait(false))
                            {
                                long remainingJournalBytes = PortableJournalTotalLimit;
                                for (int index = 0; index < prefix.PortableFiles.Length; index++)
                                {
                                    JournalFileExtent extent = prefix.PortableFiles[index];
                                    bool baseline = Path.GetExtension(extent.Path) == ".baseline";
                                    ReadOnlyMemory<byte> terminal = index == prefix.PortableFiles.Length - 1 ? prefix.TerminalFrame : default;
                                    long limit = baseline ? PortableBaselineLimit : Math.Min(PortableJournalLimit, remainingJournalBytes);
                                    await AddPrefixAsync(archive, extent.Path, extent.Length, limit, terminal, cancellationToken).ConfigureAwait(false);
                                    if (!baseline)
                                        remainingJournalBytes -= extent.Length + terminal.Length;
                                }
                            }
                            await SavePackFile.ExportAsync(packPath, savePath, archivePath, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        DeletePortableStaging(staging);
                    }
                }
            }
        }

        private static void DeletePortableStaging(DirectoryInfo staging)
        {
            try
            {
                staging.Delete(recursive: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not remove portable replay staging directory '{staging.FullName}': {error}");
            }
        }

        private static async Task AddPrefixAsync(ZipArchive archive, string path, long length, long limit, ReadOnlyMemory<byte> terminal, CancellationToken cancellationToken)
        {
            if (length <= 0 || length > limit - terminal.Length)
                throw new InvalidDataException("A portable replay entry exceeds its supported size.");
            FileStream source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            await using (source.ConfigureAwait(false))
            {
                Stream destination = await archive.CreateEntry(Path.GetFileName(path)).OpenAsync(cancellationToken).ConfigureAwait(false);
                await using (destination.ConfigureAwait(false))
                {
                    await CopyPortableEntryAsync(source, destination, length, cancellationToken).ConfigureAwait(false);
                    if (!terminal.IsEmpty)
                        await destination.WriteAsync(terminal, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private static async Task ExtractPortableJournalReplayAsync(string path, string folder, CancellationToken cancellationToken)
        {
            ZipArchive archive = await ZipFile.OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
            await using (archive.ConfigureAwait(false))
            {
                int entryCount = archive.Entries.Count;
                if (entryCount < 2 || entryCount > JournalPrefixScanner.PortableReplayEntryLimit)
                    throw new InvalidDataException("A portable replay requires a bounded, contiguous journal chain.");

                List<ZipArchiveEntry> validated = new List<ZipArchiveEntry>(entryCount);
                long remainingJournalBytes = PortableJournalTotalLimit;
                for (int index = 1; index <= RecoveryCatalog.MaxRetainedPairs; index++)
                {
                    string journal = FormattableString.Invariant($"{index:D4}.journal");
                    if (archive.GetEntry(journal) == null)
                        break;
                    ValidateEntry(FormattableString.Invariant($"{index:D4}.baseline"), PortableBaselineLimit, journal: false);
                    ValidateEntry(journal, PortableJournalLimit, journal: true);
                    for (int part = 1; validated.Count < entryCount; part++)
                    {
                        string continuation = JournalFile.ContinuationPath(journal, part);
                        if (archive.GetEntry(continuation) == null)
                            break;
                        ValidateEntry(continuation, PortableJournalLimit, journal: true);
                    }
                }
                if (validated.Count != entryCount)
                    throw new InvalidDataException("A portable replay contains duplicate, unexpected, or out-of-order journal files.");
                foreach (ZipArchiveEntry entry in validated)
                    await ExtractEntryAsync(entry).ConfigureAwait(false);

                void ValidateEntry(string filename, long limit, bool journal)
                {
                    ZipArchiveEntry entry = archive.GetEntry(filename);
                    if (entry == null || entry.Length <= 0 || entry.Length > limit)
                        throw new InvalidDataException("A portable replay entry is missing or exceeds its supported size.");
                    if (journal && (remainingJournalBytes -= entry.Length) < 0)
                        throw new InvalidDataException("A portable replay exceeds the total journal size limit.");
                    validated.Add(entry);
                }

                async Task ExtractEntryAsync(ZipArchiveEntry entry)
                {
                    Stream source = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                    await using (source.ConfigureAwait(false))
                    {
                        FileStream destination = new FileStream(Path.Combine(folder, entry.FullName), FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
                        await using (destination.ConfigureAwait(false))
                        {
                            await CopyPortableEntryAsync(source, destination, entry.Length, cancellationToken).ConfigureAwait(false);
                            if (source.ReadByte() != -1)
                                throw new InvalidDataException("A portable replay entry is longer than declared.");
                        }
                    }
                }
            }
        }

        private static async Task CopyPortableEntryAsync(Stream source, Stream destination, long length, CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[64 * 1024];
            while (length > 0)
            {
                int count = (int)Math.Min(length, buffer.Length);
                await source.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                length -= count;
            }
        }
    }
}