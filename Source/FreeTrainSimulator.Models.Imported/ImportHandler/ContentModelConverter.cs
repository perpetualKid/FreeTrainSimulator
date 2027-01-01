using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler.OpenRails;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Imported.ImportHandler
{
    public static class ContentModelConverter
    {
        private static readonly Func<ILogger, string, IDisposable> folderScope = LoggerMessage.DefineScope<string>("Import folder={FolderId}");
        private static readonly Func<ILogger, string, IDisposable> routeScope = LoggerMessage.DefineScope<string>("Import route={RouteId}");

        internal static IDisposable BeginFolderScope(ILogger logger, string folderId) => folderScope(logger, folderId);

        internal static IDisposable BeginRouteScope(ILogger logger, string routeId) => routeScope(logger, routeId);

        public static async Task<ContentModel> SetupContent(ContentModel contentModel, bool refresh, IProgress<int> progressClient, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(contentModel, nameof(contentModel));

            if (refresh = VersionInfo.Compare(contentModel.Version) > 0 || refresh)
            {
                using (ApplicationSession.BeginContentImportLogging())
                {
                    contentModel = await ContentModelImportHandler.ExpandContentModel(contentModel, cancellationToken).ConfigureAwait(false);

                    ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                    int folderCount = contentModel.ContentFolders.Length;
                    int completedCount = 0;
                    await Parallel.ForEachAsync(contentModel.ContentFolders, cancellationToken, async (folderModel, cancellationToken) =>
                    {
                        _ = await ConvertContent(folderModel, refresh, logger, cancellationToken).ConfigureAwait(false);
                        _ = Interlocked.Increment(ref completedCount);
                        progressClient?.Report(completedCount * 100 / folderCount);
                    }).ConfigureAwait(false);
                }
            }
            return contentModel;
        }

        public static async Task<ContentModel> ConvertContent(ContentModel contentModel, bool refresh, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(contentModel, nameof(contentModel));

            if (refresh = VersionInfo.Compare(contentModel.Version) > 0 || refresh)
            {
                using (ApplicationSession.BeginContentImportLogging())
                {
                    contentModel = await ContentModelImportHandler.ExpandContentModel(contentModel, cancellationToken).ConfigureAwait(false);

                    ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                    await Parallel.ForEachAsync(contentModel.ContentFolders, cancellationToken, async (folderModel, cancellationToken) =>
                    {
                        _ = await ConvertContent(folderModel, refresh, logger, cancellationToken).ConfigureAwait(false);
                    }).ConfigureAwait(false);
                }
            }
            return contentModel;
        }

        private static async Task<FolderModel> ConvertContent(FolderModel folderModel, bool refresh, ILogger logger, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));

            using (BeginFolderScope(logger, folderModel.Id))
            {
                using (ApplicationSession.BeginContentImportFolderLogging())
                {
                    return await ConvertFolder(folderModel, refresh, logger, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        private static async Task<FolderModel> ConvertFolder(FolderModel folderModel, bool refresh, ILogger logger, CancellationToken cancellationToken)
        {
            if (VersionInfo.Compare(folderModel.Version) > 0 || refresh)
            {
                Task<ImmutableArray<RouteModelHeader>> routesTask =
                    RouteModelImportHandler.ExpandRouteModels(folderModel, cancellationToken);
                Task<ImmutableArray<WagonSetModel>> wagonSetsTask =
                    WagonSetModelImportHandler.ExpandWagonSetModels(folderModel, cancellationToken);

                await Task.WhenAll(wagonSetsTask, routesTask).ConfigureAwait(false);

                ImmutableArray<RouteModelHeader> routes = await routesTask.ConfigureAwait(false);

                await Parallel.ForEachAsync(routes, cancellationToken, async (routeModel, iterationCancellationToken) =>
                {
                    using (BeginRouteScope(logger, routeModel.Id))
                    {
                        await ConvertRouteContent(routeModel, iterationCancellationToken).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }

            return folderModel;
        }

        private static async Task ConvertRouteContent(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            await Task.WhenAll(
                TrackSectionModelImportHandler.ExpandTrackSectionModel(routeModel, cancellationToken),
                PathModelImportHandler.ExpandPathModels(routeModel, cancellationToken),
                ActivityModelImportHandler.ExpandActivityModels(routeModel, cancellationToken),
                TimetableModelHandler.ExpandTimetableModels(routeModel, cancellationToken),
                WeatherModelHandler.ExpandPathModels(routeModel, cancellationToken),
                SignalConfigurationModelImportHandler.ExpandSignalConfigurationModel(routeModel, cancellationToken)
                ).ConfigureAwait(false);
            // Expanding track model needs the track sections and signal config expanded before
            await TrackModelImportHandler.ExpandTrackModel(routeModel, cancellationToken).ConfigureAwait(false);
        }
    }
}
