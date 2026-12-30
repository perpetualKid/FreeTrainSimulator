using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Handler for path models. Loads individual <see cref="PathModelHeader"/> or extended
    /// <see cref="PathModel"/> instances from disk, enumerates all paths for a route, and
    /// supports saving edited path data back to the file system.
    /// </summary>
    internal sealed class PathModelHandler : ContentHandlerBase<PathModelHeader>
    {
        public static Task<PathModelHeader> GetCore(PathModelHeader pathModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pathModel, nameof(pathModel));
            return GetCore(pathModel.Id, pathModel.Parent, cancellationToken);
        }

        public static Task<PathModelHeader> GetCore(string pathId, RouteModelHeader routeModel, CancellationToken cancellationToken)
            => FromFile(pathId, routeModel, cancellationToken);

        internal static bool Exists(string pathId, RouteModelHeader routeModel) => EffectiveFileExists(pathId, routeModel);

        public static ValueTask<PathModel> GetExtended(PathModelHeader pathModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pathModel, nameof(pathModel));
            return GetExtended(pathModel.Id, pathModel.Parent, cancellationToken);
        }

        public static async ValueTask<PathModel> GetExtended(string pathId, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel);
            cancellationToken.ThrowIfCancellationRequested();
            string key = routeModel.Hierarchy(pathId);
            if (modelTaskCache.TryGetValue(key, out Task<PathModelHeader> cached))
            {
                if (!cached.IsFaulted && !cached.IsCanceled && await cached.WaitAsync(cancellationToken).ConfigureAwait(false) is PathModel current)
                    return current;
                _ = modelTaskCache.TryRemove(new KeyValuePair<string, Task<PathModelHeader>>(key, cached));
            }
            Task<PathModelHeader> pending = modelTaskCache.GetOrAdd(key, _ => Cast(ReadPathAsync(pathId, routeModel, CancellationToken.None)));
            try
            {
                return await pending.WaitAsync(cancellationToken).ConfigureAwait(false) as PathModel;
            }
            finally
            {
                _ = modelTaskCache.TryRemove(new KeyValuePair<string, Task<PathModelHeader>>(key, pending));
            }
        }

        internal static Task<PathModel> ReadPathAsync(string pathId, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));
            cancellationToken.ThrowIfCancellationRequested();
            return FromFile<PathModel, RouteModelHeader>(pathId, routeModel, cancellationToken);
        }

        public static Task<PathModel> UpdatePath(PathModel pathModel, RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            pathModel.Initialize(routeModel);
            return ToFile(pathModel, cancellationToken);
        }

        public static async Task<ImmutableArray<PathModelHeader>> GetPaths(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel);
            cancellationToken.ThrowIfCancellationRequested();
            string key = routeModel.Hierarchy();
            if (modelSetTaskCache.TryGetValue(key, out Task<ImmutableArray<PathModelHeader>> cached))
            {
                if (!cached.IsFaulted && !cached.IsCanceled)
                    return await cached.WaitAsync(cancellationToken).ConfigureAwait(false);
                _ = modelSetTaskCache.TryRemove(new KeyValuePair<string, Task<ImmutableArray<PathModelHeader>>>(key, cached));
            }
            Task<ImmutableArray<PathModelHeader>> pending = modelSetTaskCache.GetOrAdd(key, _ => ReadEffectiveCollectionAsync(routeModel, CancellationToken.None));
            try
            {
                return await pending.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _ = modelSetTaskCache.TryRemove(new KeyValuePair<string, Task<ImmutableArray<PathModelHeader>>>(key, pending));
            }
        }

    }
}
