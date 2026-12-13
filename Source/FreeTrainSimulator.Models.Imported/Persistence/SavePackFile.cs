using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

namespace FreeTrainSimulator.Models.Imported.Persistence
{
    /// <summary>Packages a manual save and its same-stem companions in a flat ZIP archive.</summary>
    public static class SavePackFile
    {
        public static async Task ExportAsync(string packPath, string savePath, CancellationToken cancellationToken)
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
                            if (!string.Equals(companion, source, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, destination, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, temporary, StringComparison.OrdinalIgnoreCase))
                                await archive.CreateEntryFromFileAsync(companion, Path.GetFileName(companion), cancellationToken).ConfigureAwait(false);
                        }
                    }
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
        public static async Task ImportAsync(string packPath, string destinationFolder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            destinationFolder = Path.GetFullPath(destinationFolder);
            ZipArchive archive = await ZipFile.OpenReadAsync(packPath, cancellationToken).ConfigureAwait(false);
            await using (archive.ConfigureAwait(false))
            {
                HashSet<string> importedSaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => !HasExtension(entry, FileNameExtensions.TimelineFile)))
                {
                    string destination = Path.Combine(destinationFolder, entry.Name);
                    await ExtractEntryAsync(entry, destination, cancellationToken).ConfigureAwait(false);
                    if (HasExtension(entry, FileNameExtensions.SaveFile))
                    {
                        importedSaves.Add(entry.Name);
                    }
                }

                // An association can only accompany a snapshot from this pack, never one already installed.
                foreach (ZipArchiveEntry entry in archive.Entries.Where(entry => HasExtension(entry, FileNameExtensions.TimelineFile)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string saveName = Path.ChangeExtension(entry.Name, FileNameExtensions.SaveFile);
                    if (importedSaves.Contains(saveName))
                        await ExtractEntryAsync(entry, Path.Combine(destinationFolder, entry.Name), cancellationToken).ConfigureAwait(false);
                    else
                        Trace.TraceWarning($"Ignoring timeline metadata without a matching save: '{entry.Name}'.");
                }
            }
        }

        private static async Task ExtractEntryAsync(ZipArchiveEntry entry, string destination, CancellationToken cancellationToken)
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
                        await source.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    }
                }

                File.SetLastWriteTimeUtc(temporary, entry.LastWriteTime.UtcDateTime);
                cancellationToken.ThrowIfCancellationRequested();
                if (HasExtension(entry, FileNameExtensions.SaveFile))
                    File.Delete(Path.ChangeExtension(destination, FileNameExtensions.TimelineFile));
                File.Move(temporary, destination, overwrite: true);
                created = false;
            }
            finally
            {
                if (created)
                    DeleteTemporaryFile(temporary);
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
                Trace.TraceWarning($"Could not clean up temporary save-pack file '{path}': {error.Message}");
            }
        }

        private static bool HasExtension(ZipArchiveEntry entry, string extension) => string.Equals(Path.GetExtension(entry.Name), extension, StringComparison.OrdinalIgnoreCase);
    }
}