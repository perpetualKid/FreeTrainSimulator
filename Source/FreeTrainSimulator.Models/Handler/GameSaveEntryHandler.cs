using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Shim;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>Discovers native saved games and reads their headers for the save browser.</summary>
    internal sealed partial class GameSaveEntryHandler : ContentHandlerBase<GameSaveEntry>
    {
        internal const string SourceNameKey = "SourceFile";

        private static ILogger Logger => ApplicationSession.GetLogger(typeof(GameSaveEntryHandler));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipping savepoint file {FilePath}: unsupported native save format or version.")]
        private static partial void LogUnsupportedSaveFormat(ILogger logger, string filePath);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not read savepoint file {FilePath}.")]
        private static partial void LogSaveReadFailure(ILogger logger, string filePath, Exception exception);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Savepoint file {FilePath} is not a valid save point file.")]
        private static partial void LogInvalidSave(ILogger logger, string filePath, Exception exception);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Savepoint file {FilePath} refers to non-existing file.")]
        private static partial void LogMissingSave(ILogger logger, string filePath);

        internal static async Task<ImmutableArray<GameSaveEntry>> DiscoverSavePointsAsync(RouteModelHeader routeModel, string activityPrefix, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel);

            ConcurrentBag<GameSaveEntry> results = new ConcurrentBag<GameSaveEntry>();
            string saveRoot = RuntimeInfo.UserDataFolder;
            IEnumerable<string> saveFiles = SaveFileResolver.EnumerateSaveFiles(saveRoot, activityPrefix, includeDedicatedFolder: true).Union(SaveFileResolver.EnumerateMappedSaveFiles(saveRoot), StringComparer.OrdinalIgnoreCase);
            await Parallel.ForEachAsync(saveFiles, cancellationToken, async (filePath, token) =>
            {
                GameSaveEntry savePoint = await GetOrReadEntryAsync(filePath, routeModel, token).ConfigureAwait(false);
                if (savePoint != null && (savePoint.ImportedFolderName == null
                    || string.Equals(savePoint.Route, routeModel.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(savePoint);
                }
            }).ConfigureAwait(false);

            return results.ToImmutableArray();
        }

        private static async Task<GameSaveEntry> GetOrReadEntryAsync(string filePath, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string saveId = Path.GetFileNameWithoutExtension(filePath);
            string key = routeModel.Hierarchy(saveId);
            try
            {
                if (!File.Exists(filePath))
                {
                    LogMissingSave(Logger, filePath);
                    return null;
                }

                if (modelTaskCache.TryGetValue(key, out Task<GameSaveEntry> cachedTask) && cachedTask.IsCompletedSuccessfully)
                {
                    GameSaveEntry cached = await cachedTask.ConfigureAwait(false);
                    if (cached != null && string.Equals(cached.SourceFile(), filePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return cached;
                    }
                }

                GameSaveHeader header = await GameSaveModelHandler.ReadHeaderAsync(filePath, cancellationToken).ConfigureAwait(false);
                if (header == null)
                {
                    LogUnsupportedSaveFormat(Logger, filePath);
                    return null;
                }

                GameSaveEntry model = new GameSaveEntry()
                {
                    Id = saveId,
                    Name = saveId,
                    Tags = ImmutableDictionary<string, string>.Empty.Add(SourceNameKey, filePath),
                    Version = header.GameVersion,
                    Header = header,
                    ImportedFolderName = await ImportedSaveFolder.ReadAsync(filePath, header.Route, cancellationToken).ConfigureAwait(false),
                };
                model.Initialize(routeModel);
                modelTaskCache[key] = Task.FromResult(model);
                return model;
            }
            catch (InvalidDataException error)
            {
                LogInvalidSave(Logger, filePath, error);

                DateTime createdTime = DateTime.MinValue;
                string[] nameParts = saveId.Split(' ');
                if (nameParts.Length > 2 && nameParts[^2].Length > 0 && char.IsAsciiDigit(nameParts[^2][0]))
                {
                    _ = DateTime.TryParse(string.Concat(nameParts[^2], ' ', nameParts[^1]), new DateTimeFormatInfo()
                    {
                        TimeSeparator = ".",
                        DateSeparator = "-",
                    }, out createdTime);
                }

                GameSaveEntry model = new GameSaveEntry()
                {
                    Id = saveId,
                    Name = saveId,
                    Tags = ImmutableDictionary<string, string>.Empty.Add(SourceNameKey, filePath),
                    Version = "n/a",
                    ValidState = false,
                    InvalidFileTime = createdTime,
                };
                model.Initialize(routeModel);
                return model;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogSaveReadFailure(Logger, filePath, error);
                return null;
            }
        }
    }
}
