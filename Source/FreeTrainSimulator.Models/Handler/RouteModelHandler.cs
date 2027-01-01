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
        public static Task<RouteModelHeader> GetCore(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            return GetCore(routeModel.Id, routeModel.Parent, cancellationToken);
        }

        public static Task<RouteModelHeader> GetCore(string routeId, FolderModel folderModel, CancellationToken cancellationToken) => GetOrAddCore(routeId, folderModel, cancellationToken);

        public static ValueTask<RouteModel> GetExtended(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            return routeModel is RouteModel routeModelExtended ? ValueTask.FromResult(routeModelExtended) : GetExtended(routeModel.Id, routeModel.Parent, cancellationToken);
        }

        public static async ValueTask<RouteModel> GetExtended(string routeId, FolderModel folderModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));
            string key = folderModel.Hierarchy(routeId);
            cancellationToken.ThrowIfCancellationRequested();

            RouteModelHeader header = null;
            if (modelTaskCache.TryGetValue(key, out Task<RouteModelHeader> cached) && !cached.IsFaulted && !cached.IsCanceled)
            {
                header = await cached.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (header is RouteModel route)
                    return route;
            }

            cancellationToken.ThrowIfCancellationRequested();
            Task<RouteModelHeader> full;
            lock (cacheLock)
            {
                if (header != null && (!modelTaskCache.TryGetValue(key, out Task<RouteModelHeader> current) || current != cached))
                    header = null;

                modelTaskCache[key] = header == null
                    ? (full = Cast(FromFile<RouteModel, FolderModel>(routeId, folderModel, CancellationToken.None)))
                    : (full = Cast(FromFile<RouteModel, FolderModel>(header.Imported
                        ? ModelFileResolver<RouteModelHeader>.ImportedPath(routeId, folderModel)
                        : ModelFileResolver<RouteModelHeader>.NativePath(routeId, folderModel), folderModel, CancellationToken.None, resolveName: false)));
            }

            try
            {
                return await full.WaitAsync(cancellationToken).ConfigureAwait(false) as RouteModel;
            }
            finally
            {
                // A failed full read must not evict readable metadata or overwrite a newer cache entry.
                if (full.IsFaulted && header != null)
                    modelTaskCache.TryUpdate(key, cached, full);
            }
        }

        public static Task<ImmutableArray<RouteModelHeader>> GetRoutes(FolderModel folderModel, CancellationToken cancellationToken)
            => GetOrAddCollection(folderModel, cancellationToken);
    }
}