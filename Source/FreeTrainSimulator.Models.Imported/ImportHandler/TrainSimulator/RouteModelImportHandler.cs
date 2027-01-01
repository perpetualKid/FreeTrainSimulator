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
using FreeTrainSimulator.Models.Imported.Shim;

using Microsoft.Extensions.Logging;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal sealed partial class RouteModelImportHandler : ContentHandlerBase<RouteModelHeader>
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(RouteModelImportHandler));

        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Route refresh merge for folder '{FolderId}': imported={ImportedCount}, preserved={PreservedCount}, merged={MergedCount}")]
        private static partial void LogRouteRefreshMerge(ILogger logger, string folderId, int importedCount, int preservedCount, int mergedCount);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Unable to resolve source route for '{RouteId}'.")]
        private static partial void LogSourceRouteResolutionFailure(ILogger logger, string routeId, Exception exception);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Unable to read protected route '{RouteId}' during content refresh.")]
        private static partial void LogProtectedRouteReadFailure(ILogger logger, string routeId, Exception exception);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Skipping MSTS route definition '{FilePath}': RouteID is blank.")]
        private static partial void LogBlankRouteId(ILogger logger, string filePath);

        internal const string SourceNameKey = "MstsSourceRoute";

        public static async Task<ImmutableArray<RouteModelHeader>> ExpandRouteModels(FolderModel folderModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));

            ConcurrentDictionary<string, RouteModelHeader> routesForRefresh = new ConcurrentDictionary<string, RouteModelHeader>(StringComparer.OrdinalIgnoreCase);

            string sourceFolder = folderModel.MstsContentFolder().RoutesFolder;

            if (Directory.Exists(sourceFolder))
            {
                await Parallel.ForEachAsync(Directory.EnumerateDirectories(sourceFolder), cancellationToken, async (routePath, token) =>
                {
                    RouteModel importedRoute = await Convert(routePath, folderModel, token).ConfigureAwait(false);
                    if (importedRoute != null)
                        routesForRefresh[importedRoute.Id] = importedRoute;
                }).ConfigureAwait(false);
            }

            await AddRemainingSavedRouteModelHeaders(folderModel, routesForRefresh, cancellationToken).ConfigureAwait(false);

            ImmutableArray<RouteModelHeader> result = routesForRefresh.Values.ToImmutableArray();

            int importedCount = result.Count(static route => route.Imported);
            LogRouteRefreshMerge(Logger, folderModel.Id, importedCount, result.Length - importedCount, result.Length);
            return result;
        }

        private static async Task AddRemainingSavedRouteModelHeaders(FolderModel folderModel, ConcurrentDictionary<string, RouteModelHeader> routesForRefresh, CancellationToken cancellationToken)
        {
            string routesFolder = ModelFileResolver<RouteModelHeader>.FolderPath(folderModel);
            if (!Directory.Exists(routesFolder))
                return;

            await Parallel.ForEachAsync(Directory.EnumerateFiles(routesFolder, ModelFileResolver<RouteModelHeader>.WildcardSavePattern), cancellationToken, async (file, token) =>
            {
                string routeId = Path.GetFileNameWithoutExtension(file);
                if (routeId.EndsWith(fileExtension, StringComparison.OrdinalIgnoreCase))
                    routeId = routeId[..^fileExtension.Length];

                if (routesForRefresh.ContainsKey(routeId))
                    return;

                try
                {
                    RouteModelHeader routeModel = await FromFile(file, folderModel, token, resolveName: false).ConfigureAwait(false);
                    if (routeModel != null && string.Equals(routeModel.Id, routeId, StringComparison.OrdinalIgnoreCase))
                        routesForRefresh[routeId] = routeModel;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    LogProtectedRouteReadFailure(Logger, routeId, ex);
                }
            }).ConfigureAwait(false);
        }

        internal static bool TryGetSourceFolderName(RouteModelHeader routeModel, out string sourceFolderName)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            sourceFolderName = null;
            return routeModel.Tags != null && routeModel.Tags.TryGetValue(SourceNameKey, out sourceFolderName) && !string.IsNullOrWhiteSpace(sourceFolderName);
        }

        internal static bool HasResolvableSourceRoute(RouteModelHeader routeModel, string sourceFolderName)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            if (routeModel.Parent == null)
                return false;

            try
            {
                FolderStructure.ContentFolder.RouteFolder routeFolder = routeModel.Parent.MstsContentFolder().Route(sourceFolderName);
                return File.Exists(routeFolder.TrackFileName);
            }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or ArgumentException or DirectoryNotFoundException)
            {
                LogSourceRouteResolutionFailure(Logger, routeModel.Id, ex);
                return false;
            }
        }

        internal static async Task<RouteModelHeader> RefreshPersistedRouteModel(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            // Load the full route model so version migration re-persists every property and does not
            // truncate a persisted RouteModel down to its header.
            RouteModel extendedModel = await FromFile<RouteModel, FolderModel>(routeModel.Id, routeModel.Parent, cancellationToken).ConfigureAwait(false);
            if (extendedModel == null)
                return routeModel;

            extendedModel.RefreshModel();
            await Create(extendedModel, extendedModel.Parent, true, true, cancellationToken).ConfigureAwait(false);

            return extendedModel;
        }

        private static async Task<RouteModel> Convert(string routePath, FolderModel folderModel, CancellationToken cancellationToken)
        {
            FolderStructure.ContentFolder.RouteFolder routeFolder = FolderStructure.Route(routePath);
            if (!routeFolder.Valid)
                return null;

            string routeFileName = routeFolder.TrackFileName;
            RouteFile routeFile = new RouteFile(routeFileName);
            Route route = routeFile.Route;
            if (string.IsNullOrWhiteSpace(route.RouteID))
            {
                LogBlankRouteId(Logger, routeFileName);
                return null;
            }

            // these setting should be used as route specific overrides to standard values or user settings
            Dictionary<string, string> settings = new Dictionary<string, string>()
            {
                { "SingleTunnelArea",$"{route.SingleTunnelAreaM2}" }, // values for tunnel operation
                { "SingleTunnelPerimeter",$"{route.SingleTunnelPerimeterM}" }, // values for tunnel operation
                { "DoubleTunnelArea",$"{route.DoubleTunnelAreaM2}" }, // values for tunnel operation
                { "DoubleTunnelPerimeter",$"{route.DoubleTunnelPerimeterM}" }, // values for tunnel operation
                { "ForestClearDistance",$"{route.ForestClearDistance}" },   // if > 0 indicates distance from track without forest trees
                { "RemoveForestTreesFromRoads",$"{route.RemoveForestTreesFromRoads}" }, // if true removes forest trees also from roads
                { "OpenComputerTrainDoors",$"{route.OpenDoorsInAITrains}" },
                { "CurveSound",$"{route.CurveSMSNumber}" },
                { "CurveSwitchSound",$"{route.CurveSwitchSMSNumber}" },
                { "SwitchSound",$"{route.SwitchSMSNumber}" },
            };

            RouteModel routeModel = new RouteModel(route.RouteStart.Location)
            {
                Imported = true,
                Name = route.Name,
                Description = route.Description,
                MetricUnits = route.MilepostUnitsMetric,
                Id = route.RouteID,
                Tags = new Dictionary<string, string> { { SourceNameKey, routeFolder.RouteName } }.ToImmutableDictionary(),
                EnvironmentConditions = new EnumArray2D<string, SeasonType, WeatherType>(route.Environment.GetEnvironmentFileName),
                RouteKey = route.FileName,  // ie OdakyuSE - used for MKR,RDB,REF,RIT,TDB,TIT
                RouteSounds = new EnumArray<string, DefaultSoundType>(new string[]
                {
                    /// elements need to be in same order as listed in <see cref="DefaultSoundType"/>
                    route.DefaultSignalSMS, route.DefaultCrossingSMS, route.DefaultWaterTowerSMS, route.DefaultCoalTowerSMS, route.DefaultDieselTowerSMS, route.DefaultTurntableSMS,
                }),
                Graphics = new EnumArray<string, GraphicType>(new string[]
                {
                    /// elements need to be in same order as listed in <see cref="GraphicType"/>
                    route.Thumbnail, route.LoadingScreen, route.LoadingScreenWide,
                }),
                RouteConditions = new RouteConditionModel()
                {
                    Electrified = route.Electrified,
                    MaxLineVoltage = route.MaxLineVoltage,
                    OverheadWireHeight = route.OverheadWireHeight,
                    DoubleWireEnabled = string.Equals(route.DoubleWireEnabled, "On", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(route.DoubleWireEnabled, "Enabled", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(route.DoubleWireEnabled, "Yes", StringComparison.OrdinalIgnoreCase) ||
                        bool.TryParse(route.DoubleWireEnabled, out bool doubleWireEnabled) && doubleWireEnabled,
                    DoubleWireHeight = route.DoubleWireHeight,
                    TriphaseEnabled = string.Equals(route.TriphaseEnabled, "On", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(route.TriphaseEnabled, "Enabled", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(route.TriphaseEnabled, "Yes", StringComparison.OrdinalIgnoreCase) ||
                        bool.TryParse(route.TriphaseEnabled, out bool triphaseEnabled) && triphaseEnabled,
                    TriphaseWidth = route.TriphaseWidth,
                },
                SpeedRestrictions = new EnumArray<float, SpeedRestrictionType>(new float[]
                {
                    /// elements need to be in same order as listed in <see cref="SpeedRestrictionType"/>
                    route.SpeedLimit, route.TempRestrictedSpeed
                }),
                Settings = settings.ToImmutableDictionary(),
                SuperElevationRadiusSettings = route.SuperElevationHgtpRadiusM,
            };

            await Create(routeModel, folderModel, true, true, cancellationToken).ConfigureAwait(false);
            return routeModel;
        }
    }
}