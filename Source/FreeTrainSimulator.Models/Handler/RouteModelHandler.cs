using System;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Handler for route models. Loads individual <see cref="RouteModelHeader"/> or extended
    /// <see cref="RouteModel"/> instances from disk and enumerates all routes available within
    /// a content folder.
    /// </summary>
    internal sealed class RouteModelHandler : ContentHandlerBase<RouteModelHeader>
    {
        public static Task SaveAsync(RouteModel model, FolderModel folder, CancellationToken cancellationToken) => Create(model, folder, true, true, cancellationToken);

        public static Task<RouteModelHeader> GetCore(RouteModelHeader routeModel, CancellationToken cancellationToken) => GetCore(routeModel.Id, routeModel.Parent, cancellationToken);

        public static Task<RouteModelHeader> GetCore(string routeId, FolderModel folderModel, CancellationToken cancellationToken) => GetOrAddCore(routeId, folderModel, FromCompatibleHeaderFile<RouteModelHeader, FolderModel>, cancellationToken);

        public static ValueTask<RouteModel> GetExtended(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            return routeModel is RouteModel routeModelExtended ? ValueTask.FromResult(routeModelExtended) : GetExtended(routeModel.Id, routeModel.Parent, cancellationToken);
        }

        public static ValueTask<RouteModel> GetExtended(string routeId, FolderModel folderModel, CancellationToken cancellationToken) => new ValueTask<RouteModel>(GetOrAddExtended<RouteModel, FolderModel>(routeId, folderModel, waitForCachedRead: true, cancellationToken));

        public static Task<ImmutableArray<RouteModelHeader>> GetRoutes(FolderModel folderModel, CancellationToken cancellationToken) => GetOrAddCollection(folderModel, FromCompatibleHeaderFile<RouteModelHeader, FolderModel>, cancellationToken);
    }
}