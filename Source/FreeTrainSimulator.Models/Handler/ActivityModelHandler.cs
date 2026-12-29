using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Handler for activity models. Loads individual <see cref="ActivityModelHeader"/> or
    /// extended <see cref="ActivityModel"/> instances from disk, and enumerates all activities
    /// available for a given route (including synthetic Explore/ExploreActivity entries).
    /// </summary>
    internal sealed class ActivityModelHandler : ContentHandlerBase<ActivityModelHeader>
    {
        private static readonly ImmutableArray<ActivityModelHeader> exploreEntries = [CommonModelInstances.ExploreMode, CommonModelInstances.ExploreActivityMode];

        public static Task SaveAsync(ActivityModel model, RouteModelHeader route, CancellationToken cancellationToken) => Create(model, route, cancellationToken);

        public static Task<ActivityModelHeader> GetCore(ActivityModelHeader activityModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(activityModel, nameof(activityModel));
            return GetCore(activityModel.Id, activityModel.Parent, cancellationToken);
        }

        public static Task<ActivityModelHeader> GetCore(string activityId, RouteModelHeader routeModel, CancellationToken cancellationToken)
            => GetOrAddCore(activityId, routeModel, FromCompatibleHeaderFile<ActivityModelHeader, RouteModelHeader>, cancellationToken);

        public static ValueTask<ActivityModel> GetExtended(ActivityModelHeader activityModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(activityModel, nameof(activityModel));
            return activityModel is ActivityModel activityModelExtended ? ValueTask.FromResult(activityModelExtended) : GetExtended(activityModel.Id, activityModel.Parent, cancellationToken);
        }

        public static ValueTask<ActivityModel> GetExtended(string activityId, RouteModelHeader routeModel, CancellationToken cancellationToken)
            => new ValueTask<ActivityModel>(GetOrAddExtended<ActivityModel, RouteModelHeader>(activityId, routeModel, waitForCachedRead: true, cancellationToken));

        public static async Task<ImmutableArray<ActivityModelHeader>> GetActivities(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ImmutableArray<ActivityModelHeader> activities = await GetOrAddCollection(routeModel, FromCompatibleHeaderFile<ActivityModelHeader, RouteModelHeader>, cancellationToken).ConfigureAwait(false);
            return activities.AddRange(exploreEntries);
        }
    }
}
