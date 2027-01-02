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

        /// <summary>Reimports the supplied folders without discovering installations or updating the content root.</summary>
        public static async Task RefreshFolders(ImmutableArray<FolderModel> folders, IProgress<int> progressClient, CancellationToken cancellationToken)
        {
            using (ApplicationSession.BeginContentImportLogging())
            {
                await ConvertFolders(folders, progressClient, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Expands and saves the content root, then imports its folders, when forced or when the root version is older.</summary>
        public static async Task<ContentModel> SetupContent(ContentModel contentModel, bool refresh, IProgress<int> progressClient, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(contentModel, nameof(contentModel));

            if (VersionInfo.Compare(contentModel.Version) > 0 || refresh)
            {
                using (ApplicationSession.BeginContentImportLogging())
                {
                    contentModel = await ContentModelImportHandler.ExpandContentModel(contentModel, cancellationToken).ConfigureAwait(false);

                    await ConvertFolders(contentModel.ContentFolders, progressClient, cancellationToken).ConfigureAwait(false);
                }
            }
            return contentModel;
        }

        public static Task<ContentModel> ConvertContent(ContentModel contentModel, bool refresh, CancellationToken cancellationToken) => SetupContent(contentModel, refresh, null, cancellationToken);

        private static Task ConvertFolders(ImmutableArray<FolderModel> folders, IProgress<int> progress, CancellationToken cancellationToken)
        {
            ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
            int completedCount = 0;
            return Parallel.ForEachAsync(folders, cancellationToken, async (folderModel, token) =>
            {
                await ConvertFolder(folderModel, logger, token).ConfigureAwait(false);
                int completed = Interlocked.Increment(ref completedCount);
                progress?.Report(completed * 100 / folders.Length);
            });
        }

        private static async Task ConvertFolder(FolderModel folderModel, ILogger logger, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));

            using (BeginFolderScope(logger, folderModel.Id))
            {
                using (ApplicationSession.BeginContentImportFolderLogging())
                {
                    Task<ImmutableArray<RouteModelHeader>> routesTask = RouteModelImportHandler.ExpandRouteModels(folderModel, cancellationToken);
                    Task<ImmutableArray<WagonSetModel>> wagonSetsTask = WagonSetModelImportHandler.ExpandWagonSetModels(folderModel, cancellationToken);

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
            }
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
