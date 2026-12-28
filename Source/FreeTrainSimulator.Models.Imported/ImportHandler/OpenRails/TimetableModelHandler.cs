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

using Orts.Formats.OpenRails.Files;
using Orts.Formats.OpenRails.Models;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.OpenRails
{
    internal partial class TimetableModelHandler : ContentHandlerBase<TimetableModel>
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Timetable file {FilePath} refers to non-existing file.")]
        private static partial void LogMissingTimetableFile(ILogger logger, string filePath);

        internal const string SourceNameKey = "OrSourceRoute";

        public static async Task<ImmutableArray<TimetableModel>> ExpandTimetableModels(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            ConcurrentBag<TimetableModel> results = new ConcurrentBag<TimetableModel>();

            string sourceFolder = routeModel.MstsRouteFolder().OpenRailsActivitiesFolder;

            if (Directory.Exists(sourceFolder))
            {
                // load existing MSTS files
                ConcurrentBag<string> consistFiles = new ConcurrentBag<string>(Directory.EnumerateFiles(sourceFolder, "*.timetable*or"));

                await Parallel.ForEachAsync(consistFiles, cancellationToken, async (consistFile, token) =>
                {
                    Task<TimetableModel> modelTask = Convert(consistFile, routeModel, cancellationToken);

                    TimetableModel timetableModel = await modelTask.ConfigureAwait(false);
                    string key = timetableModel.Hierarchy();
                    results.Add(timetableModel);
                    modelTaskCache[key] = modelTask;
                }).ConfigureAwait(false);
            }
            ImmutableArray<TimetableModel> result = results.ToImmutableArray();
            string key = routeModel.Hierarchy();
            modelSetTaskCache[key] = Task.FromResult(result);
            _ = collectionUpdateRequired.TryRemove(key, out _);
            return result;
        }

        private static async Task<TimetableModel> Convert(string filePath, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrEmpty(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            static IEnumerable<TimetableTrainModel> BuildTrains(IEnumerable<TrainInformation> trains, string group)
            {
                return trains.Select(t =>
                {
                    if (!TimeOnly.TryParse(t.StartTime.Max(5), out TimeOnly startTime))
                        startTime = TimeOnly.FromTimeSpan(TimeSpan.FromHours(12));
                    return new TimetableTrainModel()
                    {
                        Id = t.Train,
                        Name = t.Train,
                        Briefing = t.Briefing,
                        Group = group,
                        Path = t.Path,
                        WagonSet = t.LeadingConsist,
                        WagonSetReverse = t.ReverseConsist,
                        StartTime = startTime,
                    };
                });
            }

            if (File.Exists(filePath))
            {
                TimetableModel timetableModel;

                if (Path.GetExtension(filePath).StartsWith(".timetablelist", StringComparison.OrdinalIgnoreCase))
                {
                    TimetableGroupFile groupFile = new TimetableGroupFile(filePath);
                    timetableModel = new TimetableModel()
                    {
                        Id = Path.GetFileNameWithoutExtension(filePath),
                        Name = groupFile.Description,
                        TimetableTrains = groupFile.TimeTables.SelectMany(timetable => BuildTrains(timetable.Trains, timetable.Description))?.ToImmutableArray() ?? ImmutableArray<TimetableTrainModel>.Empty,
                        Tags = new Dictionary<string, string> { { SourceNameKey, Path.GetFileName(filePath) } }.ToImmutableDictionary(),
                    };
                }
                else
                {
                    TimetableFile timetableFile = new TimetableFile(filePath);

                    timetableModel = new TimetableModel()
                    {
                        Id = Path.GetFileNameWithoutExtension(filePath),
                        Name = timetableFile.Description,
                        TimetableTrains = BuildTrains(timetableFile.Trains, timetableFile.Description)?.ToImmutableArray() ?? ImmutableArray<TimetableTrainModel>.Empty,
                        Tags = new Dictionary<string, string> { { SourceNameKey, Path.GetFileName(filePath) } }.ToImmutableDictionary(),
                    };
                }

                await routeModel.SaveImportedAsync(timetableModel, cancellationToken).ConfigureAwait(false);
                return timetableModel;
            }
            else
            {
                LogMissingTimetableFile(ApplicationSession.GetLogger(typeof(TimetableModelHandler)), filePath);
                return null;
            }
        }

    }
}
