using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Shim;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Handler that enumerates activities across all content folders and routes,
    /// wrapping each as a <see cref="TestActivityModel"/> for the automated test runner.
    /// Excludes synthetic Explore/ExploreActivity entries.
    /// </summary>
    internal sealed class TestActivityModelHandler : ContentHandlerBase<ActivityModelHeader>
    {
        public static async Task<ImmutableArray<TestActivityModel>> GetTestActivities(ContentModel contentModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(contentModel);
            cancellationToken.ThrowIfCancellationRequested();

            ImmutableArray<FolderModel> folders = contentModel.ContentFolders;
            if (folders.IsEmpty)
                return [];
            if (folders.Length == 1)
                return await LoadFolderActivities(folders[0], cancellationToken).ConfigureAwait(false);

            ImmutableArray<TestActivityModel>[] folderResults = new ImmutableArray<TestActivityModel>[folders.Length];
            await Parallel.ForEachAsync(Enumerable.Range(0, folders.Length), cancellationToken, async (index, token) =>
            {
                folderResults[index] = await LoadFolderActivities(folders[index], token).ConfigureAwait(false);
            }).ConfigureAwait(false);

            ImmutableArray<TestActivityModel>.Builder result = ImmutableArray.CreateBuilder<TestActivityModel>();
            foreach (ImmutableArray<TestActivityModel> activities in folderResults)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.AddRange(activities);
            }
            return result.ToImmutable();
        }

        private static async Task<ImmutableArray<TestActivityModel>> LoadFolderActivities(FolderModel folder, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImmutableArray<TestActivityModel>.Builder result = ImmutableArray.CreateBuilder<TestActivityModel>();
            ImmutableArray<RouteModelHeader> routes = await folder.GetRoutes(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            foreach (RouteModelHeader route in routes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ImmutableArray<ActivityModelHeader> activities = await route.GetRouteActivities(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);

                foreach (ActivityModelHeader activity in activities)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (activity.ActivityType is not Common.ActivityType.ExploreActivity and not Common.ActivityType.Explorer)
                        result.Add(new TestActivityModel(activity));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return result.ToImmutable();
        }
    }
}
