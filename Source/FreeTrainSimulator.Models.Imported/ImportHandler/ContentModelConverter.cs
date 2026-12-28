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
    public static partial class ContentModelConverter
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

        /// <summary>Converts one configured folder without discovering any other content locations.</summary>
        public static async Task ConvertConfiguredFolder(FolderModel folderModel, bool refresh, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel);
            using (ApplicationSession.BeginContentImportLogging())
            {
                ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                _ = await ConvertContent(folderModel, refresh, logger, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Converts one selected legacy consist by filename stem, independently of folder refresh.
        /// </summary>
        public static Task<FormationModel> ConvertFormation(FolderModel folderModel, string consistId, CancellationToken cancellationToken)
            => FormationModelImportHandler.ExpandFormationModel(folderModel, consistId, cancellationToken);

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
                        _ = await ConvertContent(routeModel, refresh, logger, iterationCancellationToken).ConfigureAwait(false);
                    }
                }).ConfigureAwait(false);
            }

            return folderModel;
        }

        private static async Task<RouteModelHeader> ConvertContent(RouteModelHeader routeModel, bool refresh, ILogger logger, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            bool modelVersionUpgradeRequired = VersionInfo.Compare(routeModel.Version) > 0;
            if (!modelVersionUpgradeRequired && !refresh)
                return routeModel;

            bool sourceBacked = RouteModelImportHandler.IsSourceBackedRoute(routeModel);

            // Routes without a resolvable MSTS source cannot be re-imported. Migrate them in place only when
            // the stored model version is behind the application version; otherwise preserve them untouched.
            if (!sourceBacked || !RouteModelImportHandler.HasResolvableSourceRoute(routeModel))
            {
                if (modelVersionUpgradeRequired)
                {
                    LogPersistedRouteUpgrade(logger, routeModel.Id);
                    return await RouteModelImportHandler.RefreshPersistedRouteModel(routeModel, cancellationToken).ConfigureAwait(false);
                }

                if (sourceBacked)
                    LogUnavailableRouteSource(logger, routeModel.Id);
                return routeModel;
            }

            await Task.WhenAll(
                TrackSectionModelImportHandler.ExpandTrackSectionModel(routeModel, cancellationToken),
                PathModelImportHandler.ExpandPathModels(routeModel, cancellationToken),
                ActivityModelImportHandler.ExpandActivityModels(routeModel, cancellationToken),
                TimetableModelHandler.ExpandTimetableModels(routeModel, cancellationToken),
                WeatherModelHandler.ExpandPathModels(routeModel, cancellationToken),
                SignalConfigurationModelImportHandler.ExpandSignalConfigurationModel(routeModel, cancellationToken)
                ).ConfigureAwait(false);
            // Expanding track model needs the track sections and signal config expanded before
            await Task.WhenAll(
                TrackModelImportHandler.ExpandTrackModel(routeModel, cancellationToken)
                ).ConfigureAwait(false);

            return routeModel;
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Migrating persisted route '{RouteId}' in place due to version upgrade.")]
        private static partial void LogPersistedRouteUpgrade(ILogger logger, string routeId);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Preserving source-backed route '{RouteId}' although its MSTS source is unavailable; version is already current.")]
        private static partial void LogUnavailableRouteSource(ILogger logger, string routeId);
    }
}
