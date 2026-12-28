using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Signalling;
using FreeTrainSimulator.Models.Track;

namespace FreeTrainSimulator.Models.Shim
{
    /// <summary>
    /// Extension methods for <see cref="RouteModelHeader"/> providing access to child content
    /// (paths, activities, timetables, weather, track data, signal configuration), save-point
    /// discovery and name generation, and path persistence.
    /// </summary>
    public static class RouteModelExtensions
    {
        public static ValueTask<RouteModel> GetExtended(this RouteModelHeader routeModel, CancellationToken cancellationToken) => RouteModelHandler.GetExtended(routeModel, cancellationToken);
        public static Task<ImmutableArray<PathModelHeader>> GetPaths(this RouteModelHeader routeModel, CancellationToken cancellationToken) => routeModel.GetRoutePaths(cancellationToken);
        public static Task<ImmutableArray<ActivityModelHeader>> GetActivities(this RouteModelHeader routeModel, CancellationToken cancellationToken) => routeModel.GetRouteActivities(cancellationToken);
        public static Task<ImmutableArray<TimetableModel>> GetTimetables(this RouteModelHeader routeModel, CancellationToken cancellationToken) => TimetableModelHandler.GetTimetables(routeModel, cancellationToken);
        public static Task<ImmutableArray<WeatherModelHeader>> GetWeatherFiles(this RouteModelHeader routeModel, CancellationToken cancellationToken) => WeatherModelHandler.GetWeatherFiles(routeModel, cancellationToken);
        public static Task<TrackSectionModel> GetTrackSectionModel(this RouteModelHeader routeModel, CancellationToken cancellationToken) => TrackSectionsModelHandler.GetCore(routeModel, cancellationToken);
        public static Task<SignalConfigurationModel> GetSignalConfigurationModel(this RouteModelHeader routeModel, CancellationToken cancellationToken) => SignalConfigurationModelHandler.GetCore(routeModel, cancellationToken);
        public static Task<TrackModel> GetTrackModel(this RouteModelHeader routeModel, CancellationToken cancellationToken) => TrackModelHandler.GetCore(routeModel, cancellationToken);

        public static Task SaveImportedAsync(this RouteModelHeader routeModel, ActivityModel model, CancellationToken cancellationToken) => ActivityModelHandler.SaveAsync(model, routeModel, cancellationToken);
        public static Task SaveImportedAsync(this RouteModelHeader routeModel, PathModel model, CancellationToken cancellationToken) => PathModelHandler.SaveAsync(model, routeModel, cancellationToken);
        public static Task SaveImportedAsync(this RouteModelHeader routeModel, SignalConfigurationModel model, CancellationToken cancellationToken) => SignalConfigurationModelHandler.SaveAsync(model, routeModel, cancellationToken);
        public static Task SaveImportedAsync(this RouteModelHeader routeModel, TrackModel model, CancellationToken cancellationToken) => TrackModelHandler.SaveAsync(model, routeModel, cancellationToken);
        public static Task SaveImportedAsync(this RouteModelHeader routeModel, TrackSectionModel model, CancellationToken cancellationToken) => TrackSectionsModelHandler.SaveAsync(model, routeModel, cancellationToken);
        public static Task SaveImportedAsync(this RouteModelHeader routeModel, TimetableModel model, CancellationToken cancellationToken) => TimetableModelHandler.SaveAsync(model, routeModel, cancellationToken);
        public static Task SaveImportedAsync(this RouteModelHeader routeModel, WeatherModelHeader model, CancellationToken cancellationToken) => WeatherModelHandler.SaveAsync(model, routeModel, cancellationToken);

        public static async ValueTask<ActivityModel> ActivityModel(this RouteModelHeader routeModel, string activityId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            ArgumentException.ThrowIfNullOrEmpty(activityId, nameof(activityId));

            return await ActivityModelHandler.GetExtended(activityId, routeModel, cancellationToken).ConfigureAwait(false);
        }

        public static async ValueTask<PathModel> PathModel(this RouteModelHeader routeModel, string pathId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            ArgumentException.ThrowIfNullOrEmpty(pathId, nameof(pathId));

            return await PathModelHandler.GetExtended(pathId, routeModel, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Reads a fresh native saved path by route-owned identity, without borrowing cached or edited models.</summary>
        public static Task<PathModel> PathModelUncached(this RouteModelHeader routeModel, string pathId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel);
            ArgumentException.ThrowIfNullOrWhiteSpace(pathId);

            return PathModelHandler.FromFile<PathModel, RouteModelHeader>(pathId, routeModel, cancellationToken);
        }

        public static async ValueTask<TimetableModel> TimetableModel(this RouteModelHeader routeModel, string timetableId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            ArgumentException.ThrowIfNullOrEmpty(timetableId, nameof(timetableId));

            return await TimetableModelHandler.GetCore(timetableId, routeModel, cancellationToken).ConfigureAwait(false);
        }


        public static Task<ImmutableArray<GameSaveEntry>> RefreshSavePoints(this RouteModelHeader routeModel, string activityPrefix, CancellationToken cancellationToken)
            => GameSaveEntryHandler.DiscoverSavePointsAsync(routeModel, activityPrefix, cancellationToken);

        public static string SavePointName(this RouteModelHeader routeModelHeader, ActivityType activityType)
        {
            ArgumentNullException.ThrowIfNull(routeModelHeader, nameof(routeModelHeader));
            return activityType == ActivityType.ExploreActivity ? $"ea${routeModelHeader.Id}$" : routeModelHeader.Id;
        }

        public static string SavePointName(this RouteModelHeader routeModelHeader, ActivityModelHeader activityModel)
        {
            ArgumentNullException.ThrowIfNull(routeModelHeader, nameof(routeModelHeader));
            ArgumentNullException.ThrowIfNull(activityModel, nameof(activityModel));
            return $"{routeModelHeader.Id} {activityModel.Id}";
        }

        public static string SavePointName(this RouteModelHeader routeModelHeader, TimetableModel timetableModel)
        {
            ArgumentNullException.ThrowIfNull(routeModelHeader, nameof(routeModelHeader));
            ArgumentNullException.ThrowIfNull(timetableModel, nameof(timetableModel));
            return $"{routeModelHeader.Id} {timetableModel.Id}";
        }

        /// <summary>
        /// Persists <paramref name="pathModel"/> under <paramref name="routeModel"/> while observing
        /// <paramref name="cancellationToken"/>.
        /// </summary>
        public static Task<PathModel> Save(this RouteModelHeader routeModel, PathModel pathModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            ArgumentNullException.ThrowIfNull(pathModel, nameof(pathModel));

            return PathModelHandler.UpdatePath(pathModel, routeModel, cancellationToken);
        }
    }
}
