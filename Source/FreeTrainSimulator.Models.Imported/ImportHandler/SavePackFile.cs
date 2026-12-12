using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace FreeTrainSimulator.Models.Imported.ImportHandler
{
    /// <summary>Packages a manual save and its same-stem companions in a flat ZIP archive.</summary>
    public static class SavePackFile
    {
        public static void Export(string packPath, string savePath)
        {
            string destination = Path.GetFullPath(packPath);
            string source = Path.GetFullPath(savePath);
            if (string.Equals(destination, source, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The save pack cannot replace the source save.", nameof(packPath));

            string temporary = Path.Combine(Path.GetDirectoryName(destination), $"{Guid.NewGuid():N}.savepack.tmp");
            bool created = false;
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    using (ZipArchive archive = new ZipArchive(stream, ZipArchiveMode.Create))
                    {
                        archive.CreateEntryFromFile(source, Path.GetFileName(source));
                        foreach (string companion in Directory.EnumerateFiles(Path.GetDirectoryName(source), Path.GetFileNameWithoutExtension(source) + ".*"))
                        {
                            if (!string.Equals(companion, source, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, destination, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(companion, temporary, StringComparison.OrdinalIgnoreCase))
                                archive.CreateEntryFromFile(companion, Path.GetFileName(companion));
                        }
                    }
                }
                File.Move(temporary, destination, overwrite: true);
                created = false;
            }
            finally
            {
                if (created)
                {
                    try
                    {
                        File.Delete(temporary);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not clean up temporary save pack '{temporary}': {error.Message}");
                    }
                }
            }
        }

        public static void Import(string packPath, string destinationFolder)
        {
            using (ZipArchive archive = ZipFile.OpenRead(packPath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                    entry.ExtractToFile(Path.Combine(destinationFolder, entry.Name), overwrite: true);
            }
        }
    }
}