using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.IO;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Base;

using MemoryPack;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Abstract base class for content model handlers, providing MemoryPack-based file
    /// serialization/deserialization, task-level caching of individual models and model
    /// collections, and directory management. Concrete handlers derive from this to add
    /// domain-specific loading and query logic.
    /// </summary>
    /// <typeparam name="TModel">The model type managed by this handler.</typeparam>
    public abstract partial class ContentHandlerBase<TModel> where TModel : ModelBase
    {
        protected static readonly string fileExtension = ModelFileResolver<TModel>.FileExtension;
        protected static readonly ConcurrentDictionary<string, bool> collectionUpdateRequired = new ConcurrentDictionary<string, bool>();

        protected static readonly ConcurrentDictionary<string, Task<TModel>> modelTaskCache = new ConcurrentDictionary<string, Task<TModel>>(StringComparer.OrdinalIgnoreCase);
        protected static readonly ConcurrentDictionary<string, Task<ImmutableArray<TModel>>> modelSetTaskCache = new ConcurrentDictionary<string, Task<ImmutableArray<TModel>>>(StringComparer.OrdinalIgnoreCase);

        protected static readonly Lock cacheLock = new Lock();

        internal protected static async Task<TModel> FromFile<TContainer>(string name, TContainer parent, CancellationToken cancellationToken, bool resolveName = true) where TContainer : ModelBase
        {
            string path = resolveName ? SelectReadPath(name, parent) : name;
            return await ReadModelAsync<TModel>(path, parent, true, cancellationToken).ConfigureAwait(false);
        }

        internal protected static async Task<TExtendedModel> FromFile<TExtendedModel, TContainer>(string name, TContainer parent, CancellationToken cancellationToken, bool resolveName = true) where TExtendedModel : TModel where TContainer : ModelBase
        {
            string path = resolveName ? SelectReadPath(name, parent) : name;
            return await ReadModelAsync<TExtendedModel>(path, parent, false, cancellationToken).ConfigureAwait(false);
        }

        private static async Task<TActual> ReadModelAsync<TActual>(string path, ModelBase parent, bool ignoreSerializationErrors, CancellationToken cancellationToken) where TActual : TModel
        {
            if (!File.Exists(path))
                return null;

            TActual model = null;
            try
            {
                FileShare share = ModelFileResolver<TModel>.ImportAware ? FileShare.Read | FileShare.Delete : FileShare.Read;
                model = await FileStreamOperations.ReadAsync(path, share, 4096, FileOptions.None, DeserializeAsync, cancellationToken).ConfigureAwait(false);
                if (model != null)
                {
                    if (ModelFileResolver<TModel>.FileImported(path))
                        model = model with { Imported = true };
                    model.Initialize(parent);
                }
            }
            catch (MemoryPackSerializationException) when (ignoreSerializationErrors) { }
            return model;

            static async Task<TActual> DeserializeAsync(FileStream stream, CancellationToken token) => await MemoryPackSerializer.DeserializeAsync<TActual>(stream, null, token).ConfigureAwait(false);
        }

        internal protected static Task<TActual> ToFile<TActual>(TActual model, CancellationToken cancellationToken) where TActual : TModel => ToFile(model, true, cancellationToken);

        private protected static async Task<TActual> ToFile<TActual>(TActual model, bool refreshVersion, CancellationToken cancellationToken) where TActual : TModel
        {
            ArgumentNullException.ThrowIfNull(model);
            cancellationToken.ThrowIfCancellationRequested();

            if (ModelFileResolver<TModel>.ImportAware)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(model.Id);

                if (model.Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || model.Id.Contains('/', StringComparison.Ordinal) || model.Id.Contains('\\', StringComparison.Ordinal))
                    throw new ArgumentException("Expected a model ID, not a file path.", nameof(model));
            }

            string targetFileName = model.Imported
                ? ModelFileResolver<TModel>.ImportedPath(model.Id, model.Parent)
                : ModelFileResolver<TModel>.NativePath(model.Id, model.Parent);

            if (refreshVersion)
                model.RefreshModel();

            try
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(targetFileName));

                await FileStreamOperations.PublishOrReplaceAsync(targetFileName, (stream, token) => MemoryPackSerializer.SerializeAsync(stream, model, null, token), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogSaveFailure(ApplicationSession.GetLogger(typeof(ContentHandlerBase<TModel>)), ex.Message);
                throw;
            }

            if (ModelFileResolver<TModel>.ImportAware)
            {
                string key = model.Parent.Hierarchy(model.Id);
                lock (cacheLock)
                {
                    modelTaskCache.TryRemove(key, out _);
                    modelSetTaskCache.TryRemove(model.Parent.Hierarchy(), out _);
                }
            }
            return model;
        }

        protected static bool EffectiveFileExists(string id, ModelBase parent) => File.Exists(SelectReadPath(id, parent));

        private static string SelectReadPath(string id, ModelBase parent)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
            if (Path.IsPathRooted(id) || id.Contains('/', StringComparison.Ordinal) || id.Contains('\\', StringComparison.Ordinal) || id.Contains('\0', StringComparison.Ordinal))
                return null;

            string nativePath = ModelFileResolver<TModel>.NativePath(id, parent);
            return ModelFileResolver<TModel>.ImportAware && !File.Exists(nativePath) ? ModelFileResolver<TModel>.ImportedPath(id, parent) : nativePath;
        }

        private static IEnumerable<string> EnumerateEffectiveFiles(ModelBase parent)
        {
            string folder = ModelFileResolver<TModel>.FolderPath(parent);
            if (!Directory.Exists(folder))
                yield break;

            string nativeEnding = ModelFileResolver<TModel>.NativeEnding;
            string importedEnding = ModelFileResolver<TModel>.ImportedEnding;
            HashSet<string> nativeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> nativeFiles = new List<string>();
            List<string> importedFiles = new List<string>();
            foreach (string file in Directory.EnumerateFiles(folder, ModelFileResolver<TModel>.WildcardPattern))
            {
                string name = Path.GetFileName(file);
                if (name.Length > nativeEnding.Length && name.EndsWith(nativeEnding, StringComparison.OrdinalIgnoreCase))
                {
                    _ = nativeIds.Add(name[..^nativeEnding.Length]);
                    nativeFiles.Add(file);
                }
                else if (name.Length > importedEnding.Length && name.EndsWith(importedEnding, StringComparison.OrdinalIgnoreCase))
                    importedFiles.Add(file);
            }

            foreach (string file in nativeFiles)
                yield return file;
            foreach (string file in importedFiles)
                if (!nativeIds.Contains(Path.GetFileName(file)[..^importedEnding.Length]))
                    yield return file;
        }

        protected static async Task<ImmutableArray<TModel>> ReadEffectiveCollectionAsync<TContainer>(TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImmutableArray<TModel>.Builder models = ImmutableArray.CreateBuilder<TModel>();
            foreach (string file in EnumerateEffectiveFiles(parent))
            {
                cancellationToken.ThrowIfCancellationRequested();
                TModel model = await FromFile(file, parent, cancellationToken, resolveName: false).ConfigureAwait(false);
                if (model != null)
                    models.Add(model);
            }
            return models.ToImmutable();
        }

        internal protected static Task Create<TActual, TContainer>(TActual model, TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase where TActual : TModel
        {
            return Create(model, parent, true, false, cancellationToken);
        }

        internal protected static async Task Create<TActual, TContainer>(TActual model, TContainer parent, bool saveModel, bool createDirectory, CancellationToken cancellationToken) where TContainer : ModelBase where TActual : TModel
        {
            ArgumentNullException.ThrowIfNull(model, nameof(model));

            model.Initialize(parent);

            if (saveModel)
                model = await ToFile(model, cancellationToken).ConfigureAwait(false);

            if (createDirectory)
            {
                string directory = ModelFileResolver<TModel>.FolderPath(model);
                if (!Directory.Exists(directory))
                {
                    try
                    {
                        _ = Directory.CreateDirectory(directory);
                    }
                    catch (Exception ex)
                    {
                        LogDirectoryCreationFailure(ApplicationSession.GetLogger(typeof(ContentHandlerBase<TModel>)), ex.Message);
                        throw;
                    }
                }
            }
        }

        /// <summary>
        /// Returns the cached load task for a single model identified by <paramref name="id"/> within
        /// <paramref name="parent"/>, starting and caching a fresh <see cref="FromFile{TContainer}"/> load when none
        /// is cached or the cached load faulted, and marking the parent collection for refresh.
        /// </summary>
        protected static Task<TModel> GetOrAddCore<TContainer>(string id, TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            ArgumentNullException.ThrowIfNull(parent, nameof(parent));
            string key = parent.Hierarchy(id);

            if (ModelFileResolver<TModel>.ImportAware)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Task.FromCanceled<TModel>(cancellationToken);
                lock (cacheLock)
                {
                    if (!modelTaskCache.TryGetValue(key, out Task<TModel> pending) || pending.IsFaulted || pending.IsCanceled)
                        modelTaskCache[key] = pending = FromFile(id, parent, CancellationToken.None);
                    return pending.WaitAsync(cancellationToken);
                }
            }

            if (!modelTaskCache.TryGetValue(key, out Task<TModel> modelTask) || modelTask.IsFaulted)
            {
                modelTaskCache[key] = modelTask = FromFile(id, parent, cancellationToken);
                collectionUpdateRequired[parent.Hierarchy()] = true;
            }
            return modelTask;
        }

        /// <summary>
        /// Returns the cached collection task for all models under <paramref name="parent"/>, reloading from disk
        /// when the collection was marked for refresh, is uncached, or the cached load faulted.
        /// </summary>
        protected static Task<ImmutableArray<TModel>> GetOrAddCollection<TContainer>(TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            ArgumentNullException.ThrowIfNull(parent, nameof(parent));
            string key = parent.Hierarchy();

            if (ModelFileResolver<TModel>.ImportAware)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Task.FromCanceled<ImmutableArray<TModel>>(cancellationToken);
                lock (cacheLock)
                {
                    if (!modelSetTaskCache.TryGetValue(key, out Task<ImmutableArray<TModel>> pending) || pending.IsFaulted || pending.IsCanceled)
                        modelSetTaskCache[key] = pending = LoadFromFolder(parent, CancellationToken.None);
                    return pending.WaitAsync(cancellationToken);
                }
            }

            if (collectionUpdateRequired.TryRemove(key, out _) || !modelSetTaskCache.TryGetValue(key, out Task<ImmutableArray<TModel>> modelSetTask) || modelSetTask.IsFaulted)
            {
                modelSetTaskCache[key] = modelSetTask = LoadFromFolder(parent, cancellationToken);
            }

            return modelSetTask;
        }

        private static async Task<ImmutableArray<TModel>> LoadFromFolder<TContainer>(TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            bool importAware = ModelFileResolver<TModel>.ImportAware;
            IEnumerable<string> files;
            if (importAware)
            {
                files = EnumerateEffectiveFiles(parent);
            }
            else
            {
                string folder = ModelFileResolver<TModel>.FolderPath(parent);
                if (!Directory.Exists(folder))
                    return ImmutableArray<TModel>.Empty;
                files = Directory.EnumerateFiles(folder, ModelFileResolver<TModel>.WildcardSavePattern);
            }

            ConcurrentBag<TModel> results = new ConcurrentBag<TModel>();
            await Parallel.ForEachAsync(files, cancellationToken, async (file, token) =>
            {
                string id;
                if (importAware)
                {
                    int endingLength = ModelFileResolver<TModel>.FileImported(file) ? ModelFileResolver<TModel>.ImportedEnding.Length : ModelFileResolver<TModel>.NativeEnding.Length;
                    id = Path.GetFileName(file)[..^endingLength];
                }
                else
                {
                    id = Path.GetFileNameWithoutExtension(file);
                    if (id.EndsWith(fileExtension, StringComparison.OrdinalIgnoreCase))
                        id = id[..^fileExtension.Length];
                }

                TModel model = await GetOrAddCore(id, parent, token).ConfigureAwait(false);
                if (model != null)
                    results.Add(model);
            }).ConfigureAwait(false);

            return results.ToImmutableArray();
        }

        /// <summary>
        /// Cast a Full Model task to Base Model task to mimic task covariance
        /// </summary>
        protected static async Task<TModel> Cast<TExtendedModel>(Task<TExtendedModel> t) where TExtendedModel : TModel => t != null ? await t.ConfigureAwait(false) : null;

        [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "{ErrorMessage}")]
        private static partial void LogSaveFailure(ILogger logger, string errorMessage);

        [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "{ErrorMessage}")]
        private static partial void LogDirectoryCreationFailure(ILogger logger, string errorMessage);
    }
}
