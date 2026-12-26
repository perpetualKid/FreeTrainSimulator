using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Base;

namespace FreeTrainSimulator.Models.Handler
{
    /// <summary>
    /// Thread-safe cache of declared file-storage metadata, keyed by model type.
    /// Types without a declared attribute are cached as <see cref="ModelResolverAttribute.Empty"/>;
    /// file and parent-folder resolution apply their own fallbacks.
    /// </summary>
    internal static class ModelResolverCache
    {
        private static readonly ConcurrentDictionary<Type, ModelResolverAttribute> modelResolvers = new ConcurrentDictionary<Type, ModelResolverAttribute>();

        internal static ModelResolverAttribute GetDeclaredMetadata(Type modelType) =>
            modelResolvers.GetOrAdd(modelType, static type => type.GetCustomAttributes(typeof(ModelResolverAttribute), false).Cast<ModelResolverAttribute>().FirstOrDefault() ?? ModelResolverAttribute.Empty);
    }

    /// <summary>
    /// Holds the root directory under which all models are persisted. Defaults to the user-data
    /// root (<see cref="RuntimeInfo.UserDataFolder"/>) and can be redirected to isolate model
    /// persistence from the real content store (for example, so tests never touch user content).
    /// </summary>
    internal static class ModelStore
    {
        private static string contentRoot = Path.GetFullPath(RuntimeInfo.UserDataFolder);

        internal static string ContentRoot => contentRoot;

        internal static void RedirectContentRoot(string root)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(root, nameof(root));
            contentRoot = Path.GetFullPath(root);
        }
    }

    /// <summary>
    /// Resolves file system paths for model persistence. Combines the model's
    /// <see cref="ModelResolverAttribute"/> metadata (folder and extension) with the parent
    /// hierarchy to produce deterministic file and folder paths under the user-data root.
    /// </summary>
    /// <typeparam name="TModel">The model type whose storage paths are resolved.</typeparam>
    public static class ModelFileResolver<TModel> where TModel : ModelBase
    {
        private static string contentRoot => ModelStore.ContentRoot;

        private static class ModelTypeCache
        {
            private static readonly ModelResolverAttribute resolverAttribute = ModelResolverCache.GetDeclaredMetadata(typeof(TModel));

            internal static string FileExtension { get; } = ReferenceEquals(resolverAttribute, ModelResolverAttribute.Empty) ? $".{typeof(TModel).Name}.invalid" : resolverAttribute.FileExtension;
            internal static string SubFolder => resolverAttribute.Folder ?? string.Empty;
        }

        private static string FolderPathInternal(ModelBase parent)
        {
            return parent != null ? Path.Combine(FolderPathInternal(parent.Parent) ?? Path.Combine(contentRoot, ModelResolverCache.GetDeclaredMetadata(parent.GetType()).Folder), FileName(parent)) : null;
        }

#pragma warning disable CA1000 // Do not declare static members on generic types
        public static string FileExtension => ModelTypeCache.FileExtension;
        public static string SubFolder => ModelTypeCache.SubFolder;
        public static string FileName(ModelBase instance) => instance?.Id;

        public static string FilePath<TOther>(string modelId, TOther parent) where TOther : ModelBase
        {
            return Path.GetFullPath(Path.Combine(FolderPathInternal(parent) ?? contentRoot, SubFolder, modelId + FileExtension));
        }

        public static string FilePath(TModel model)
        {
            return Path.GetFullPath(Path.Combine(FolderPathInternal(model?.Parent) ?? contentRoot, SubFolder, FileName(model) + FileExtension));
        }

        public static string FolderPath(ModelBase parent)
        {
            return Path.GetFullPath(Path.Combine(FolderPathInternal(parent) ?? contentRoot, SubFolder));
        }

        public static string WildcardPattern => $"*{FileExtension}.*";
        public static string WildcardSavePattern => $"*{FileExtension}{ContentHandlerBase<TModel>.SaveStateExtension}";

#pragma warning restore CA1000 // Do not declare static members on generic types
    }
}
