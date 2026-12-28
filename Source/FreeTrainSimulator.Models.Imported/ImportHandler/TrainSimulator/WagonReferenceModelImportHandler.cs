using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Imported.Shim;

using Microsoft.Extensions.Logging;

using Orts.Formats.Msts.Files;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal partial class WagonReferenceModelImportHandler : ContentHandlerBase<WagonReferenceModel>
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(WagonReferenceModelImportHandler));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Wagon or engine file {FilePath} refers to wagon Id {WagonId}. Renaming to {SourceName}.")]
        private static partial void LogWagonRename(ILogger logger, string filePath, string wagonId, string sourceName);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Wagon or engine file {FilePath} refers to non-existing file.")]
        private static partial void LogMissingWagonFile(ILogger logger, string filePath);

        internal const string SourceNameKey = "MstsSourceTrainCar";
        private static readonly string[] sourceFileExtensions = new[] { "*.wag", "*.eng" };

        public static WagonReferenceModel Missing = new WagonReferenceModel()
        {
            Id = "<unknown>",
            Name = "Missing",
        };

        public static WagonReferenceModel LocomotiveAny = new WagonReferenceModel()
        {
            Id = "<Any>",
            Name = "- Any Locomotive -",
        };

        public static async Task<ImmutableArray<WagonReferenceModel>> ExpandWagonModels(FolderModel folderModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));

            ConcurrentBag<WagonReferenceModel> results = new ConcurrentBag<WagonReferenceModel>();

            string sourceFolder = folderModel.MstsContentFolder().TrainSetsFolder;

            if (Directory.Exists(sourceFolder))
            {
                // load existing MSTS files
                IEnumerable<string> wagonFiles = sourceFileExtensions.SelectMany(extension =>
                        Directory.EnumerateFiles(sourceFolder, extension, new EnumerationOptions()
                        {
                            RecurseSubdirectories = true,
                            MaxRecursionDepth = 1,
                        }));

                await Parallel.ForEachAsync(wagonFiles, cancellationToken, async (wagonFile, token) =>
                    {
                        Task<WagonReferenceModel> modelTask = Cast(Convert(wagonFile, folderModel, cancellationToken));

                        WagonReferenceModel wagonModel = await modelTask.ConfigureAwait(false);
                        string key = wagonModel.Hierarchy();
                        results.Add(wagonModel);
                        modelTaskCache[key] = modelTask;

                    }).ConfigureAwait(false);
            }
            string key = folderModel.Hierarchy();
            ImmutableArray<WagonReferenceModel> result = results.ToImmutableArray();
            modelSetTaskCache[key] = Task.FromResult(result);
            _ = collectionUpdateRequired.TryRemove(key, out _);
            return result;
        }

        private static async Task<WagonReferenceModel> Convert(string filePath, FolderModel folderModel, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrEmpty(filePath, nameof(filePath));
            ArgumentNullException.ThrowIfNull(folderModel, nameof(folderModel));

            if (File.Exists(filePath))
            {
                WagonReferenceModel wagonReferenceModel = null;

                switch (Path.GetExtension(filePath).ToUpperInvariant())
                {
                    case ".WAG":
                        WagonFile wagon = new WagonFile(filePath);

                        wagonReferenceModel = new WagonReferenceModel()
                        {
                            Name = wagon.Name.Trim(),
                            Id = wagon.Name.Trim(),
                            TrainCarType = Common.TrainCarType.Wagon,
                            Tags = new Dictionary<string, string> { { SourceNameKey, Path.GetFileNameWithoutExtension(filePath) } }.ToImmutableDictionary(),
                        };
                        break;
                    case ".ENG":
                        EngineFile engine = new EngineFile(filePath);

                        wagonReferenceModel = new WagonReferenceModel()
                        {
                            Name = engine.Name.Trim(),
                            Id = engine.Name.Trim(),
                            TrainCarType = Common.TrainCarType.Engine,
                            Tags = new Dictionary<string, string> { { SourceNameKey, Path.GetFileNameWithoutExtension(filePath) } }.ToImmutableDictionary(),
                        };
                        break;
                }
                //this is the case where a file may have been renamed but not the path id, ie. in case of copy cloning, so adopting the filename as path id
                if (string.IsNullOrEmpty(wagonReferenceModel.Id) || !string.Equals(wagonReferenceModel.Tags[SourceNameKey].Trim(), wagonReferenceModel.Id, StringComparison.OrdinalIgnoreCase))
                {
                    LogWagonRename(Logger, filePath, wagonReferenceModel.Id, wagonReferenceModel.Tags[SourceNameKey]);
                    wagonReferenceModel = wagonReferenceModel with { Id = wagonReferenceModel.Tags[SourceNameKey] };
                }
                await folderModel.SaveImportedAsync(wagonReferenceModel, cancellationToken).ConfigureAwait(false);
                return wagonReferenceModel;
            }
            else
            {
                LogMissingWagonFile(Logger, filePath);
                return null;
            }
        }
    }
}
