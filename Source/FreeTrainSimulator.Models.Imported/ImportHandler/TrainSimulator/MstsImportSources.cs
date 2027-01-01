using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    /// <summary>
    /// Provides MSTS import source file selection.
    /// </summary>
    /// <remarks>Streams clean filenames immediately. Only whitespace variants wait for discovery
    /// to finish, so a later clean filename can take precedence.</remarks>
    internal static partial class MstsImportSources
    {
        [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Skipping duplicate MSTS source '{Skipped}' in favor of '{Selected}'.")]
        private static partial void LogDuplicate(ILogger logger, string skipped, string selected);

        internal static IEnumerable<string> DedupWhitespaceVariants(this IEnumerable<string> files, ILogger logger)
        {
            // Rolling stock can share a stem across trainset folders and file types.
            static string SourceKey(string file) => Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file).Trim() + Path.GetExtension(file));

            HashSet<string> clean = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> deferred = new List<string>();
            foreach (string file in files)
            {
                ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(file.AsSpan());
                if (stem.Trim().Length != stem.Length)
                    deferred.Add(file);
                else if (clean.Add(file))
                    yield return file;
                else if (clean.TryGetValue(file, out string existing))
                    LogDuplicate(logger, file, existing);
            }

            foreach (IGrouping<string, string> group in deferred.GroupBy(SourceKey, StringComparer.OrdinalIgnoreCase))
            {
                bool alreadyImported = clean.TryGetValue(group.Key, out string selected);
                selected ??= group.MinBy(file => file.Length);
                foreach (string file in group)
                {
                    if (file != selected)
                        LogDuplicate(logger, file, selected);
                }
                if (!alreadyImported)
                    yield return selected;
            }
        }
    }
}