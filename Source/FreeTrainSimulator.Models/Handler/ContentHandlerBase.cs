using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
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
        public const string SaveStateExtension = FileNameExtensions.SaveFile;
        protected const int MaxContentHeaderLength = 64 * 1024;

        protected static readonly string fileExtension = ModelFileResolver<TModel>.FileExtension;
        protected static readonly ConcurrentDictionary<string, bool> collectionUpdateRequired = new ConcurrentDictionary<string, bool>();

        protected static readonly ConcurrentDictionary<string, Task<TModel>> modelTaskCache = new ConcurrentDictionary<string, Task<TModel>>(StringComparer.OrdinalIgnoreCase);
        protected static readonly ConcurrentDictionary<string, Task<ImmutableArray<TModel>>> modelSetTaskCache = new ConcurrentDictionary<string, Task<ImmutableArray<TModel>>>(StringComparer.OrdinalIgnoreCase);

        protected static void ValidateFileId(string id, string parameterName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id, parameterName);

            if (id.EndsWith('.') || id.EndsWith(' ') || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Expected a model ID, not a file path.", parameterName);
        }

        internal protected static async Task<TModel> FromFile<TContainer>(string name, TContainer parent, CancellationToken cancellationToken, bool resolveName = true) where TContainer : ModelBase
        {
            string path = resolveName ? ModelFileResolver<TModel>.FilePath(name, parent) + SaveStateExtension : name;
            return await ReadModelAsync<TModel>(path, parent, ignoreSerializationErrors: true, cancellationToken).ConfigureAwait(false);
        }

        internal protected static async Task<TExtendedModel> FromFile<TExtendedModel, TContainer>(string name, TContainer parent, CancellationToken cancellationToken, bool resolveName = true) where TExtendedModel : TModel where TContainer : ModelBase
        {
            string path = resolveName ? ModelFileResolver<TModel>.FilePath<TContainer>(name, parent) + SaveStateExtension : name;
            return await ReadModelAsync<TExtendedModel>(path, parent, ignoreSerializationErrors: false, cancellationToken).ConfigureAwait(false);
        }

        protected static Task<THeader> FromHeaderFile<THeader, TContainer>(string id, TContainer parent, CancellationToken cancellationToken)
            where THeader : TModel, IMemoryPackable<THeader>, new() where TContainer : ModelBase
            => ReadHeaderAsync<THeader, TContainer>(id, parent, preserveExistingRead: false, cancellationToken);

        protected static Task<THeader> FromCompatibleHeaderFile<THeader, TContainer>(string id, TContainer parent, CancellationToken cancellationToken)
            where THeader : TModel, IMemoryPackable<THeader>, new() where TContainer : ModelBase
            => ReadHeaderAsync<THeader, TContainer>(id, parent, preserveExistingRead: true, cancellationToken);

        private static async Task<THeader> ReadHeaderAsync<THeader, TContainer>(string id, TContainer parent, bool preserveExistingRead, CancellationToken cancellationToken)
            where THeader : TModel, IMemoryPackable<THeader>, new() where TContainer : ModelBase
        {
            string path = ModelFileResolver<TModel>.FilePath(id, parent) + SaveStateExtension;
            if (!File.Exists(path))
                return null;

            try
            {
                THeader header = await HeaderModelHandler<THeader>.ReadAsync(path, MaxContentHeaderLength, cancellationToken).ConfigureAwait(false);
                header.Initialize(parent);
                return header;
            }
            catch (InvalidDataException error)
            {
                // Previously published models had no header size limit and could contain only a header.
                if (preserveExistingRead && await ReadModelAsync<THeader>(path, parent, ignoreSerializationErrors: true, cancellationToken).ConfigureAwait(false) is THeader compatible)
                    return compatible;

                LogHeaderLoadFailure(ApplicationSession.GetLogger(typeof(ContentHandlerBase<TModel>)), path, error);
                return null;
            }
        }

        protected static Task<TExtendedModel> GetOrAddExtended<TExtendedModel, TContainer>(string id, TContainer parent, CancellationToken cancellationToken)
            where TExtendedModel : TModel where TContainer : ModelBase
            => GetOrAddExtended<TExtendedModel, TContainer>(id, parent, waitForCachedRead: false, cancellationToken);

        protected static async Task<TExtendedModel> GetOrAddExtended<TExtendedModel, TContainer>(string id, TContainer parent, bool waitForCachedRead, CancellationToken cancellationToken)
            where TExtendedModel : TModel where TContainer : ModelBase
        {
            ArgumentNullException.ThrowIfNull(parent);
            string key = parent.Hierarchy(id);
            _ = modelTaskCache.TryGetValue(key, out Task<TModel> cached);
            if (waitForCachedRead && cached != null && !cached.IsCompleted)
            {
                try
                {
                    await cached.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cached.IsCanceled && !cancellationToken.IsCancellationRequested)
                {
                    // This open was not canceled; retry using its own token.
                }
            }
            if (cached?.IsCompletedSuccessfully == true && await cached.ConfigureAwait(false) is TExtendedModel extended)
                return extended;

            // Browsing must never wait for a payload read or inherit a payload failure.
            TExtendedModel model = await FromFile<TExtendedModel, TContainer>(id, parent, cancellationToken).ConfigureAwait(false);
            if (model != null)
            {
                Task<TModel> loaded = Task.FromResult<TModel>(model);
                if (cached == null ? modelTaskCache.TryAdd(key, loaded) : modelTaskCache.TryUpdate(key, loaded, cached))
                    collectionUpdateRequired[parent.Hierarchy()] = true;
            }

            return model;
        }

        protected static async Task SaveWithHeader<THeader, TExtendedModel>(TExtendedModel model, ModelBase parent, CancellationToken cancellationToken)
            where THeader : TModel, IMemoryPackable<THeader>, new() where TExtendedModel : THeader
        {
            ArgumentNullException.ThrowIfNull(model, nameof(model));
            ArgumentNullException.ThrowIfNull(parent, nameof(parent));

            cancellationToken.ThrowIfCancellationRequested();
            model.Initialize(parent);
            _ = await ToFile(model, async (stream, token) =>
            {
                await MemoryPackSerializer.SerializeAsync(stream, model, null, token).ConfigureAwait(false);
                await HeaderModelHandler<THeader>.ValidateStagedSizeAsync(stream, MaxContentHeaderLength, token).ConfigureAwait(false);
            }, FileAccess.ReadWrite, cancellationToken).ConfigureAwait(false);
            modelTaskCache[model.Hierarchy()] = Task.FromResult<TModel>(model);
            collectionUpdateRequired[parent.Hierarchy()] = true;
        }

        private static async Task<TActual> ReadModelAsync<TActual>(string path, ModelBase parent, bool ignoreSerializationErrors, CancellationToken cancellationToken) where TActual : TModel
        {
            if (!File.Exists(path))
                return null;

            TActual model = null;
            try
            {
                model = await FileStreamOperations.ReadAsync(path, FileShare.Read, 4096, FileOptions.None, DeserializeAsync, cancellationToken).ConfigureAwait(false);
                model?.Initialize(parent);
            }
            catch (MemoryPackSerializationException) when (ignoreSerializationErrors) { }
            return model;

            static async Task<TActual> DeserializeAsync(FileStream stream, CancellationToken token) =>
                await MemoryPackSerializer.DeserializeAsync<TActual>(stream, null, token).ConfigureAwait(false);
        }

        internal protected static Task<TActual> ToFile<TActual>(TActual model, CancellationToken cancellationToken) where TActual : TModel =>
            ToFile(model, (stream, token) => MemoryPackSerializer.SerializeAsync(stream, model, null, token), FileAccess.Write, cancellationToken);

        private static async Task<TActual> ToFile<TActual>(TActual model, Func<FileStream, CancellationToken, ValueTask> write, FileAccess access, CancellationToken cancellationToken) where TActual : TModel
        {
            ArgumentNullException.ThrowIfNull(model, nameof(model));
            cancellationToken.ThrowIfCancellationRequested();

            string targetFileName = ModelFileResolver<TModel>.FilePath(model) + SaveStateExtension;
            model.RefreshModel();

            try
            {
                _ = Directory.CreateDirectory(Path.GetDirectoryName(targetFileName));

                await FileStreamOperations.PublishOrReplaceAsync(targetFileName, access, write, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogSaveFailure(ApplicationSession.GetLogger(typeof(ContentHandlerBase<TModel>)), ex.Message);
                throw;
            }
            return model;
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
        /// is cached or the cached load faulted or was canceled, and marking the parent collection for refresh.
        /// </summary>
        protected static Task<TModel> GetOrAddCore<TContainer>(string id, TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
            => GetOrAddCore(id, parent, (name, container, token) => FromFile(name, container, token), cancellationToken);

        protected static Task<TModel> GetOrAddCore<TContainer>(string id, TContainer parent, Func<string, TContainer, CancellationToken, Task<TModel>> readModel, CancellationToken cancellationToken) where TContainer : ModelBase
            => GetOrAddCore(id, parent, readModel, invalidateCollection: true, cancellationToken);

        protected static Task<TModel> GetOrAddSingleton<TContainer>(TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            ArgumentNullException.ThrowIfNull(parent);
            return GetOrAddCore(parent.Id, parent, (id, container, token) => FromFile(id, container, token), invalidateCollection: false, cancellationToken);
        }

        private static Task<TModel> GetOrAddCore<TContainer>(string id, TContainer parent, Func<string, TContainer, CancellationToken, Task<TModel>> readModel, bool invalidateCollection, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            ArgumentNullException.ThrowIfNull(parent, nameof(parent));
            ArgumentNullException.ThrowIfNull(readModel, nameof(readModel));

            string key = parent.Hierarchy(id);

            if (!modelTaskCache.TryGetValue(key, out Task<TModel> modelTask) || modelTask.IsFaulted || modelTask.IsCanceled)
            {
                modelTaskCache[key] = modelTask = readModel(id, parent, cancellationToken);
                if (invalidateCollection)
                    collectionUpdateRequired[parent.Hierarchy()] = true;
            }

            return modelTask;
        }

        /// <summary>
        /// Returns the cached collection task for all models under <paramref name="parent"/>, reloading from disk
        /// when the collection was marked for refresh, is uncached, or the cached load faulted.
        /// </summary>
        protected static Task<ImmutableArray<TModel>> GetOrAddCollection<TContainer>(TContainer parent, CancellationToken cancellationToken) where TContainer : ModelBase
            => GetOrAddCollection(parent, (id, container, token) => FromFile(id, container, token), cancellationToken);

        protected static Task<ImmutableArray<TModel>> GetOrAddCollection<TContainer>(TContainer parent, Func<string, TContainer, CancellationToken, Task<TModel>> readModel, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            ArgumentNullException.ThrowIfNull(parent, nameof(parent));
            string key = parent.Hierarchy();

            if (collectionUpdateRequired.TryRemove(key, out _) || !modelSetTaskCache.TryGetValue(key, out Task<ImmutableArray<TModel>> modelSetTask) || modelSetTask.IsFaulted || modelSetTask.IsCanceled)
            {
                modelSetTaskCache[key] = modelSetTask = LoadFromFolder(parent, readModel, cancellationToken);
            }

            return modelSetTask;
        }

        private static async Task<ImmutableArray<TModel>> LoadFromFolder<TContainer>(TContainer parent, Func<string, TContainer, CancellationToken, Task<TModel>> readModel, CancellationToken cancellationToken) where TContainer : ModelBase
        {
            string folder = ModelFileResolver<TModel>.FolderPath(parent);
            string pattern = ModelFileResolver<TModel>.WildcardSavePattern;

            ConcurrentBag<TModel> results = new ConcurrentBag<TModel>();

            // Load each model file in the parent folder; a missing folder simply yields an empty collection.
            if (Directory.Exists(folder))
            {
                await Parallel.ForEachAsync(Directory.EnumerateFiles(folder, pattern), cancellationToken, async (file, token) =>
                {
                    string id = Path.GetFileNameWithoutExtension(file);

                    if (id.EndsWith(fileExtension, StringComparison.OrdinalIgnoreCase))
                        id = id[..^fileExtension.Length];

                    TModel model = await GetOrAddCore(id, parent, readModel, token).ConfigureAwait(false);
                    if (null != model)
                        results.Add(model);
                }).ConfigureAwait(false);
            }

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

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Unable to read content header '{Path}'.")]
        private static partial void LogHeaderLoadFailure(ILogger logger, string path, Exception error);
    }
}
