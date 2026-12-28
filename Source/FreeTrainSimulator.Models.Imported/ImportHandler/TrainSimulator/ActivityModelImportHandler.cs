using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Imported.Shim;

using Microsoft.Extensions.Logging;

using Orts.Formats.Msts.Files;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal sealed partial class ActivityModelImportHandler : ContentHandlerBase<ActivityModelHeader>
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(ActivityModelImportHandler));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not read activity file {FilePath}.")]
        private static partial void LogActivityFileUnavailable(ILogger logger, string filePath, Exception exception);

        [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Could not read activity file {FilePath}.")]
        private static partial void LogActivityReadError(ILogger logger, string filePath, Exception exception);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not read service file {FilePath} for activity {ActivityName}.")]
        private static partial void LogServiceFileUnavailable(ILogger logger, string filePath, string activityName, Exception exception);

        [LoggerMessage(EventId = 4, Level = LogLevel.Error, Message = "Could not read service file {FilePath} for activity {ActivityName}.")]
        private static partial void LogServiceReadError(ILogger logger, string filePath, string activityName, Exception exception);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Activity file {FilePath} refers to non-existing file.")]
        private static partial void LogMissingActivityFile(ILogger logger, string filePath);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Skipping activity file {ActivityFile}: referenced file {ReferenceFile} was not found.")]
        private static partial void LogMissingActivityReference(ILogger logger, string activityFile, string referenceFile);

        internal const string SourceNameKey = "MstsSourceActivity";

        public static async Task<ImmutableArray<ActivityModelHeader>> ExpandActivityModels(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            ConcurrentBag<ActivityModelHeader> results = new ConcurrentBag<ActivityModelHeader>();

            string sourceFolder = routeModel.MstsRouteFolder().ActivitiesFolder;
            if (Directory.Exists(sourceFolder))
            {
                // load existing MSTS files
                ConcurrentDictionary<string, string> activityFiles = new ConcurrentDictionary<string, string>(Directory.EnumerateFiles(sourceFolder, "*.act").
                    ToDictionary(Path.GetFileNameWithoutExtension), StringComparer.OrdinalIgnoreCase);

                await Parallel.ForEachAsync(activityFiles, cancellationToken, async (path, token) =>
                {
                    Task<ActivityModelHeader> modelTask = Cast(Convert(path.Value, routeModel, cancellationToken));
                    ActivityModelHeader activityModel = await modelTask.ConfigureAwait(false);
                    if (null != activityModel)
                    {
                        string key = activityModel.Hierarchy();
                        results.Add(activityModel);
                        modelTaskCache[key] = modelTask;
                    }
                }).ConfigureAwait(false);
            }

            ImmutableArray<ActivityModelHeader> result = results.Concat(new ActivityModelHeader[] { CommonModelInstances.ExploreMode, CommonModelInstances.ExploreActivityMode }).ToImmutableArray();
            string key = routeModel.Hierarchy();
            modelSetTaskCache[key] = Task.FromResult(result);
            _ = collectionUpdateRequired.TryRemove(key, out _);
            return result;
        }

        private static async Task<ActivityModel> Convert(string filePath, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrEmpty(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            if (File.Exists(filePath))
            {
                ActivityFile activityFile;
                try
                {
                    activityFile = new ActivityFile(filePath);
                }
                // The legacy activity reader opens the traffic file while parsing Traffic_Definition.
                catch (FileNotFoundException error) when (string.Equals(Path.GetExtension(error.FileName), ".trf", StringComparison.OrdinalIgnoreCase))
                {
                    LogMissingActivityReference(Logger, filePath, error.FileName);
                    return null;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    LogActivityFileUnavailable(Logger, filePath, ex);
                    return null;
                }
                catch (Exception ex) when (ex is SystemException)
                {
                    LogActivityReadError(Logger, filePath, ex);
                    return null;
                }

                ServiceFile srvFile;
                string servicePath = null;
                try
                {
                    servicePath = routeModel.MstsRouteFolder().ServiceFile(activityFile.Activity.PlayerServices.Name);
                    srvFile = new ServiceFile(servicePath);
                }
                catch (FileNotFoundException error) when (servicePath != null && string.Equals(error.FileName, servicePath, StringComparison.Ordinal))
                {
                    LogMissingActivityReference(Logger, filePath, error.FileName);
                    return null;
                }
                catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                {
                    LogServiceFileUnavailable(Logger, servicePath ?? filePath, activityFile.Activity.Header.Name, ex);
                    return null;
                }
                catch (Exception ex) when (ex is SystemException)
                {
                    LogServiceReadError(Logger, servicePath ?? filePath, activityFile.Activity.Header.Name, ex);
                    return null;
                }

                // use average if both probabilities > 0, else use only the one which is > 0, else 0
                static int CombinedHazardProbability(int workers, int animals) => workers > 0 && animals > 0 ? (workers + animals) / 2 : workers > 0 ? workers : animals > 0 ? animals : 0;

                // these setting should be used as activity specific overrides to standard values or user settings
                Dictionary<string, string> settings = new Dictionary<string, string>()
                {
                    { "LoadStationStock",$"{activityFile.Activity.Header.LoadStationsPopulationFile}" },
                };

                ActivityModel activityModel = new ActivityModel()
                {
                    Id = Path.GetFileNameWithoutExtension(filePath),
                    Name = string.IsNullOrEmpty(activityFile.Activity.Header.Name) ?
                        $"unnamed (@ {Path.GetFileNameWithoutExtension(filePath)})" : activityFile.Activity.Header.Name,
                    Description = activityFile.Activity.Header.Description,
                    Briefing = activityFile.Activity.Header.Briefing,
                    StartTime = TimeOnly.FromTimeSpan(activityFile.Activity.Header.StartTime),
                    Season = activityFile.Activity.Header.Season,
                    Weather = activityFile.Activity.Header.Weather,
                    Difficulty = activityFile.Activity.Header.Difficulty,
                    Duration = activityFile.Activity.Header.Duration,
                    ActivityType = ActivityType.Activity,
                    PathId = activityFile.Activity.Header.PathID,
                    ConsistId = srvFile.TrainConfig,
                    Tags = new Dictionary<string, string> { { SourceNameKey, Path.GetFileNameWithoutExtension(filePath) } }.ToImmutableDictionary(),
                    FuelLevels = new EnumArray<int, FuelType>((FuelType fuelType) => fuelType switch
                    {
                        FuelType.Water => activityFile.Activity.Header.FuelWater,
                        FuelType.Coal => activityFile.Activity.Header.FuelCoal,
                        FuelType.Diesel => activityFile.Activity.Header.FuelDiesel,
                        _ => throw new NotImplementedException(),
                    }),
                    InitialSpeed = activityFile.Activity.Header.StartingSpeed,
                    HazardProbability = CombinedHazardProbability(activityFile.Activity.Header.Workers, activityFile.Activity.Header.Animals),
                    Settings = settings.ToImmutableDictionary(),
                };

                await routeModel.SaveImportedAsync(activityModel, cancellationToken).ConfigureAwait(false);
                return activityModel;
            }
            else
            {
                LogMissingActivityFile(Logger, filePath);
                return null;
            }
        }
    }
}
