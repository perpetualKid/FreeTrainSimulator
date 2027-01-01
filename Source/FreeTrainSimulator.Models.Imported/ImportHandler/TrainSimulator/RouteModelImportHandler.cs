using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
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

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Skipping MSTS route definition '{FilePath}': RouteID is blank.")]
        private static partial void LogBlankRouteId(ILogger logger, string filePath);

        internal const string SourceNameKey = "MstsSourceRoute";

        public static async Task<ImmutableArray<RouteModelHeader>> ExpandRouteModels(FolderModel folderModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));

            ConcurrentDictionary<string, RouteModelHeader> importedRoutes = new ConcurrentDictionary<string, RouteModelHeader>(StringComparer.OrdinalIgnoreCase);

            string sourceFolder = folderModel.MstsContentFolder().RoutesFolder;

            if (Directory.Exists(sourceFolder))
            {
                await Parallel.ForEachAsync(Directory.EnumerateDirectories(sourceFolder), cancellationToken, async (routePath, token) =>
                {
                    RouteModel importedRoute = await Convert(routePath, folderModel, token).ConfigureAwait(false);
                    if (importedRoute != null)
                        importedRoutes[importedRoute.Id] = importedRoute;
                }).ConfigureAwait(false);
            }

            return importedRoutes.Values.ToImmutableArray();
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