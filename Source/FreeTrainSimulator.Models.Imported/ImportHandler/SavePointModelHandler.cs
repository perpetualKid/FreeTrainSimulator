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
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Imported.ImportHandler
{
    // Savepoints models are transient, not persisted
    internal partial class SavePointModelHandler : ContentHandlerBase<SavePointModel>
    {
        internal const string SourceNameKey = "MstsSourceRoute";

        private static ILogger Logger => ApplicationSession.GetLogger(typeof(SavePointModelHandler));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Skipping savepoint file {FilePath}: unsupported native save format or version.")]
        private static partial void LogUnsupportedSaveFormat(ILogger logger, string filePath);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not read savepoint file {FilePath}.")]
        private static partial void LogSaveReadFailure(ILogger logger, string filePath, Exception exception);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Savepoint file {FilePath} is not a valid save point file.")]
        private static partial void LogInvalidSave(ILogger logger, string filePath, Exception exception);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Savepoint file {FilePath} refers to non-existing file.")]
        private static partial void LogMissingSave(ILogger logger, string filePath);

        public static Task<SavePointModel> GetCore(SavePointModel savePointModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(savePointModel, nameof(savePointModel));
            return GetCore(savePointModel.Id, savePointModel.Parent, cancellationToken);
        }

        public static Task<SavePointModel> GetCore(string savepointId, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            string key = routeModel.Hierarchy(savepointId);

            if (!modelTaskCache.TryGetValue(key, out Task<SavePointModel> modelTask) || modelTask.IsFaulted)
            {
                modelTaskCache[key] = modelTask = FromFile(savepointId, routeModel, cancellationToken);
                collectionUpdateRequired[routeModel.Hierarchy()] = true;
            }

            return modelTask;
        }

        public static Task<ImmutableArray<SavePointModel>> GetSavePoints(RouteModelHeader routeModel, string activityPrefix, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            string key = routeModel.Hierarchy(activityPrefix);

            if (collectionUpdateRequired.TryRemove(key, out _) || !modelSetTaskCache.TryGetValue(key, out Task<ImmutableArray<SavePointModel>> modelSetTask) || modelSetTask.IsFaulted)
            {
                modelSetTaskCache[key] = modelSetTask = ExpandSavePointModels(routeModel, activityPrefix, cancellationToken);
            }

            return modelSetTask;
        }

        public static async Task<ImmutableArray<SavePointModel>> ExpandSavePointModels(RouteModelHeader routeModel, string activityPrefix, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            ConcurrentBag<SavePointModel> results = new ConcurrentBag<SavePointModel>();

            IEnumerable<string> saveFiles = SaveFileResolver.EnumerateSaveFiles(RuntimeInfo.UserDataFolder, activityPrefix, includeDedicatedFolder: true)
                .Union(SaveFileResolver.EnumerateMappedSaveFiles(RuntimeInfo.UserDataFolder), StringComparer.OrdinalIgnoreCase);
            await Parallel.ForEachAsync(saveFiles, cancellationToken, async (savePoint, token) =>
            {
                Task<SavePointModel> modelTask = Cast(Convert(savePoint, routeModel, token));

                SavePointModel savePointModel = await modelTask.ConfigureAwait(false);

                if (savePointModel != null && (savePointModel.ImportedFolderName == null
                    || string.Equals(savePointModel.Route, routeModel.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(savePointModel);
                    // This cache is keyed by the legacy stem, not by a physical save path.
                    if (string.Equals(Path.GetDirectoryName(savePoint), Path.TrimEndingDirectorySeparator(RuntimeInfo.UserDataFolder), StringComparison.OrdinalIgnoreCase))
                        modelTaskCache[savePointModel.Hierarchy()] = modelTask;
                }
            }).ConfigureAwait(false);

            ImmutableArray<SavePointModel> result = results.ToImmutableArray();
            string key = routeModel.Hierarchy();
            modelSetTaskCache[key] = Task.FromResult(result);
            return result;
        }

        private static async Task<SavePointModel> Convert(string filePath, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrEmpty(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            if (File.Exists(filePath))
            {
                try
                {
                    GameSaveHeader saveState = await GameSaveFile.ReadHeaderAsync(filePath, cancellationToken).ConfigureAwait(false);
                    if (saveState == null)
                    {
                        LogUnsupportedSaveFormat(Logger, filePath);
                        return null;
                    }
                    SavePointModel result = new SavePointModel()
                    {
                        Name = Path.GetFileNameWithoutExtension(filePath),
                        Version = saveState.GameVersion,
                        ValidState = null,
                        Route = saveState.Route,
                        DrivingSession = saveState.DrivingSession,
                        ImportedFolderName = await ImportedSaveFolder.ReadAsync(filePath, saveState.Route, cancellationToken).ConfigureAwait(false),
                        Path = saveState.Path,
                        GameTime = new DateTime().AddSeconds(saveState.GameTime).TimeOfDay,
                        RealTime = saveState.RealSaveTime.ToLocalTime(),
                        CurrentTile = saveState.PlayerLocation.Tile,
                        DistanceTravelled = Math.Sqrt(WorldLocation.GetDistanceSquared(saveState.PlayerLocation, saveState.InitialLocation)),
                        MultiplayerGame = saveState.MultiplayerGame,
                        //Debrief Eval
                        DebriefEvaluation = saveState.DebriefEvaluation,
                        Tags = new Dictionary<string, string> { { SourceNameKey, filePath } }.ToImmutableDictionary(),
                    };
                    return result;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException && error is not InvalidDataException)
                {
                    LogSaveReadFailure(Logger, filePath, error);
                    return null;
                }
                catch (InvalidDataException error)
                {
                    //not a valid savepoint
                    LogInvalidSave(Logger, filePath, error);

                    DateTime createdTime = DateTime.MinValue;
                    string[] nameParts = Path.GetFileNameWithoutExtension(filePath).Split(' ');
                    if (nameParts.Length > 2 && char.IsAsciiDigit(nameParts[^2][0]) && char.IsAsciiDigit(nameParts[^2][0]))
                    {
                        _ = DateTime.TryParse(string.Concat(nameParts[^2], ' ', nameParts[^1]), new DateTimeFormatInfo()
                        {
                            TimeSeparator = ".",
                            DateSeparator = "-",
                        },
                        out createdTime);
                    }

                    return new SavePointModel()
                    {
                        Name = Path.GetFileNameWithoutExtension(filePath),
                        Version = "n/a",
                        ValidState = false,
                        Route = routeModel.Id,
                        Path = "<Invalid Savepoint>",
                        GameTime = TimeSpan.Zero,
                        RealTime = createdTime,
                        CurrentTile = Tile.Zero,
                        DistanceTravelled = 0,
                        MultiplayerGame = false,
                        //Debrief Eval
                        DebriefEvaluation = false,
                        Tags = new Dictionary<string, string> { { SourceNameKey, filePath } }.ToImmutableDictionary(),
                    };
                }
            }
            else
            {
                LogMissingSave(Logger, filePath);
                return null;
            }
        }
    }
}
