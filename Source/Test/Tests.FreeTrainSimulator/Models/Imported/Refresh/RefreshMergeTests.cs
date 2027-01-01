using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Track;

using MemoryPack;

using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models.Imported.Refresh
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RefreshMergeTests
    {
        [TestMethod]
        public async Task RouteListReusesCachedFullModelUntilRouteModelWrite()
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                CancellationToken token = CancellationToken.None;
                RouteModel imported = new RouteModel(WorldLocation.None) { Id = TemporaryRoute.RouteId, Name = "Initial import", Imported = true };
                await RouteModelHandler.Create(imported, source.Folder, token).ConfigureAwait(false);
                RouteModel full = await RouteModelHandler.GetExtended(TemporaryRoute.RouteId, source.Folder, token).ConfigureAwait(false);
                RouteModelHeader listed = (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single();
                Assert.AreSame(full, listed);

                await RouteModelHandler.ToFile(imported with { Name = "Authored route", Imported = false }, token).ConfigureAwait(false);

                listed = (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single();
                RouteModel current = await RouteModelHandler.GetExtended(listed, token).ConfigureAwait(false);
                Assert.IsFalse(current.Imported);
                Assert.AreEqual("Authored route", current.Name);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task RouteModelReadsStayCachedUntilApplicationWrites(bool browseFirst)
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                CancellationToken token = CancellationToken.None;
                RouteModel imported = new RouteModel(WorldLocation.None) { Id = TemporaryRoute.RouteId, Name = "Initial import", Imported = true };
                await RouteModelHandler.Create(imported, source.Folder, token).ConfigureAwait(false);
                RouteModelHeader header = browseFirst
                    ? (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single()
                    : await RouteModelHandler.GetCore(TemporaryRoute.RouteId, source.Folder, token).ConfigureAwait(false);
                Assert.IsTrue(header.Imported);
                Assert.IsFalse(header is RouteModel);
                string importFile = ModelFileResolver<RouteModelHeader>.FilePath(header) + FileNameExtensions.ImportedFile;
                using (FileStream fileLock = File.Open(importFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.AreSame(header, (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single());
                    Assert.AreSame(header, await RouteModelHandler.GetCore(TemporaryRoute.RouteId, source.Folder, token).ConfigureAwait(false));
                }
                RouteModel full = await RouteModelHandler.GetExtended(header, token).ConfigureAwait(false);

                using (FileStream fileLock = File.Open(importFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.AreSame(full, await RouteModelHandler.GetExtended(TemporaryRoute.RouteId, source.Folder, token).ConfigureAwait(false));
                    Assert.AreSame(full, await RouteModelHandler.GetCore(TemporaryRoute.RouteId, source.Folder, token).ConfigureAwait(false));
                    Assert.AreSame(header, (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single());
                }

                await RouteModelHandler.ToFile(imported with { Name = "Refreshed import" }, token).ConfigureAwait(false);
                RouteModelHeader refreshed = (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single();
                Assert.IsTrue(refreshed.Imported);
                Assert.AreEqual("Refreshed import", refreshed.Name);
                Assert.AreEqual(refreshed.Name, (await RouteModelHandler.GetExtended(refreshed, token).ConfigureAwait(false)).Name);

                await RouteModelHandler.ToFile(imported with { Name = "Authored route", Imported = false }, token).ConfigureAwait(false);
                RouteModelHeader native = await RouteModelHandler.GetCore(TemporaryRoute.RouteId, source.Folder, token).ConfigureAwait(false);
                Assert.IsFalse(native.Imported);
                Assert.AreEqual("Authored route", native.Name);
                Assert.AreSame(native, (await RouteModelHandler.GetRoutes(source.Folder, token).ConfigureAwait(false)).Single());
                Assert.AreEqual(native.Name, (await RouteModelHandler.GetExtended(native, token).ConfigureAwait(false)).Name);
            }
        }

        [TestMethod]
        public async Task VersionRefreshUpdatesImportedRouteAndSectionsWithoutReadingAuthoredPath()
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                CapturingLogger logger = new CapturingLogger();
                source.WriteSource("Original import", "Original description", 10);
                await RefreshFolder(source.Folder, false, logger).ConfigureAwait(false);
                RouteModel initial = await RouteModelHandler.GetExtended(TemporaryRoute.RouteId, source.Folder, CancellationToken.None).ConfigureAwait(false);
                Assert.IsTrue(initial.Imported);
                Assert.AreEqual("Original import", initial.Name);
                Assert.AreEqual(10f, (await initial.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false)).TrackSections[1].Length);

                PathModel path = await PathModelHandler.UpdatePath(new PathModel { Id = "Authored", Name = "Authored path" }, initial, CancellationToken.None).ConfigureAwait(false);
                string pathFile = ModelFileResolver<PathModelHeader>.FilePath(path) + FileNameExtensions.SaveFile;
                string trackFile = ModelFileResolver<TrackModel>.FilePath(TemporaryRoute.RouteId, initial) + FileNameExtensions.SaveFile;
                byte[] pathBefore = await File.ReadAllBytesAsync(pathFile).ConfigureAwait(false);
                Assert.IsTrue(File.Exists(trackFile));
                File.Delete(trackFile);

                source.WriteSource("Refreshed import", "Refreshed description", 25);
                using (FileStream pathLock = File.Open(pathFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await RefreshFolder(source.Folder, false, logger).ConfigureAwait(false);
                }
                Assert.AreSequenceEqual(pathBefore, await File.ReadAllBytesAsync(pathFile).ConfigureAwait(false));
                Assert.IsTrue(File.Exists(trackFile));
                RouteModelHeader listed = (await RouteModelHandler.GetRoutes(source.Folder, CancellationToken.None).ConfigureAwait(false)).Single();
                RouteModel effective = await RouteModelHandler.GetExtended(listed, CancellationToken.None).ConfigureAwait(false);
                Assert.IsTrue(listed.Imported);
                Assert.AreEqual("Refreshed import", listed.Name);
                Assert.AreEqual("Refreshed import", effective.Name);
                Assert.AreEqual("Refreshed description", effective.Description);
                Assert.AreEqual(TemporaryRoute.DatabaseKey, effective.RouteKey);
                TrackSectionModel sections = await effective.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false);
                Assert.AreEqual(25f, sections.TrackSections[1].Length);
            }
        }

        [TestMethod]
        [DataRow(true, false)]
        [DataRow(false, false)]
        [DataRow(true, true)]
        public async Task RefreshRebuildsImportedInfrastructureWithoutChangingProtectedRouteModel(bool matchingBinding, bool lockProtectedFile)
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                source.WriteSource("Fresh import", "Imported description", 21);
                Directory.CreateDirectory(Path.Combine(source.Folder.ContentPath, "Routes", "NoRouteDefinition"));
                RouteModel legacy = new RouteModel(WorldLocation.None)
                {
                    Id = TemporaryRoute.RouteId,
                    Name = "Protected route model",
                    RouteKey = matchingBinding ? TemporaryRoute.DatabaseKey : "AnotherDatabase",
                    Tags = ImmutableDictionary<string, string>.Empty.Add(RouteModelImportHandler.SourceNameKey, TemporaryRoute.SourceName),
                };
                legacy.Initialize(source.Folder);
                await SaveRouteModelAsync(legacy, CancellationToken.None).ConfigureAwait(false);
                string routeModelPath = ModelFileResolver<RouteModelHeader>.FilePath(legacy);
                string protectedFile = routeModelPath + FileNameExtensions.SaveFile;
                byte[] before = await File.ReadAllBytesAsync(protectedFile).ConfigureAwait(false);
                string trackFile = ModelFileResolver<TrackModel>.FilePath(TemporaryRoute.RouteId, legacy) + FileNameExtensions.SaveFile;
                RouteModel unrelated = new RouteModel(WorldLocation.None) { Id = "NativeOnly", Name = "Unrelated native route", Version = "0.0.0" };
                unrelated.Initialize(source.Folder);
                await SaveRouteModelAsync(unrelated, CancellationToken.None).ConfigureAwait(false);

                using (FileStream fileLock = lockProtectedFile ? File.Open(protectedFile, FileMode.Open, FileAccess.Read, FileShare.None) : null)
                {
                    await RefreshFolder(source.Folder, true, new CapturingLogger()).ConfigureAwait(false);
                }
                Assert.AreSequenceEqual(before, await File.ReadAllBytesAsync(protectedFile).ConfigureAwait(false));
                Assert.IsTrue(File.Exists(trackFile));
                Assert.IsTrue(File.Exists(routeModelPath + FileNameExtensions.ImportedFile));
                ImmutableArray<RouteModelHeader> routes = await RouteModelHandler.GetRoutes(source.Folder, CancellationToken.None).ConfigureAwait(false);
                Assert.HasCount(2, routes);
                RouteModelHeader migrated = routes.Single(route => route.Id == unrelated.Id);
                Assert.AreEqual(unrelated.Name, migrated.Name);
                Assert.IsFalse(migrated.Imported);
                Assert.IsLessThanOrEqualTo(0, VersionInfo.Compare(migrated.Version));
                RouteModelHeader listed = routes.Single(route => route.Id == TemporaryRoute.RouteId);
                Assert.AreEqual(legacy.Name, listed.Name);
                Assert.IsFalse(listed.Imported);
                RouteModel effective = await RouteModelHandler.GetExtended(TemporaryRoute.RouteId, source.Folder, CancellationToken.None).ConfigureAwait(false);
                Assert.AreEqual(legacy.Name, effective.Name);
                Assert.AreEqual(legacy.RouteKey, effective.RouteKey);
                Assert.IsFalse(effective.Imported);
                TrackSectionModel sections = await effective.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false);
                Assert.AreEqual(21f, sections.TrackSections[1].Length);
            }
        }

        [TestMethod]
        public async Task ConvertContentRefreshesOutdatedRouteAndLogsScopedRouteDecisions()
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            ContentModel contentModel = new ContentModel();
            FolderModel folderModel = new FolderModel($"Folder-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-content-{uniqueSuffix}"), contentModel);

            contentModel = contentModel with
            {
                ContentFolders = ImmutableArray.Create(folderModel),
            };
            contentModel.Initialize(null);

            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = $"Route-Outdated-{uniqueSuffix}",
                Name = "Outdated Model Native Route",
                Version = "0.0.0",
                RouteKey = "OutdatedRouteKey",
                Settings = new Dictionary<string, string> { { "SampleSetting", "SampleValue" } }.ToImmutableDictionary(),
            };
            routeModel.Initialize(folderModel);

            await SaveRouteModelAsync(routeModel, CancellationToken.None).ConfigureAwait(false);
            RouteModel unavailableRoute = new RouteModel(WorldLocation.None)
            {
                Id = $"Route-Unavailable-{uniqueSuffix}",
                Name = "Unavailable Source Route",
                Version = VersionInfo.Version,
                Tags = new Dictionary<string, string>
                {
                    { RouteModelImportHandler.SourceNameKey, $"MissingRoute-{uniqueSuffix}" },
                }.ToImmutableDictionary(),
            };
            unavailableRoute.Initialize(folderModel);
            await SaveRouteModelAsync(unavailableRoute, CancellationToken.None).ConfigureAwait(false);

            CapturingLogger logger = new CapturingLogger();
            await RefreshFolder(folderModel, true, logger).ConfigureAwait(false);

            Assert.HasCount(2, logger.Entries);
            AssertRouteLog(logger, LogLevel.Information, 1, folderModel.Id, routeModel.Id);
            AssertRouteLog(logger, LogLevel.Warning, 2, folderModel.Id, unavailableRoute.Id);

            RouteModel refreshedRoute = await RouteModelHandler.GetExtended(routeModel.Id, folderModel, CancellationToken.None).ConfigureAwait(false);
            Assert.IsNotNull(refreshedRoute);
            Assert.IsLessThanOrEqualTo(0, VersionInfo.Compare(refreshedRoute.Version));
            Assert.IsFalse(RouteModelImportHandler.TryGetSourceFolderName(refreshedRoute, out _));
            Assert.AreEqual("OutdatedRouteKey", refreshedRoute.RouteKey);
            Assert.IsTrue(refreshedRoute.Settings.ContainsKey("SampleSetting"));
        }

        [TestMethod]
        public async Task RefreshPersistedRouteModelPreservesExtendedDataWhenMigratingOutdatedRoute()
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            ContentModel contentModel = new ContentModel();
            FolderModel folderModel = new FolderModel($"Folder-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-content-{uniqueSuffix}"), contentModel);
            folderModel.Initialize(contentModel);

            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = $"Route-Extended-{uniqueSuffix}",
                Name = "Extended Model Native Route",
                Version = "0.0.0",
                RouteKey = "ExtendedRouteKey",
                Settings = new Dictionary<string, string> { { "SampleSetting", "SampleValue" } }.ToImmutableDictionary(),
            };
            routeModel.Initialize(folderModel);

            await SaveRouteModelAsync(routeModel, CancellationToken.None).ConfigureAwait(false);

            // GetCore returns a header-only instance, mirroring the input the refresh pipeline feeds the migration.
            RouteModelHeader persistedHeader = await RouteModelHandler.GetCore(routeModel.Id, folderModel, CancellationToken.None).ConfigureAwait(false);
            Assert.IsFalse(persistedHeader is RouteModel);

            _ = await RouteModelImportHandler.RefreshPersistedRouteModel(persistedHeader, CancellationToken.None).ConfigureAwait(false);

            RouteModel reloaded = await ReadPersistedRouteModelAsync(routeModel, CancellationToken.None).ConfigureAwait(false);
            Assert.IsNotNull(reloaded);
            Assert.AreEqual("ExtendedRouteKey", reloaded.RouteKey);
            Assert.IsTrue(reloaded.Settings.ContainsKey("SampleSetting"));
            Assert.IsLessThanOrEqualTo(0, VersionInfo.Compare(reloaded.Version));
        }

        [TestMethod]
        public async Task ExpandRouteModelsPreservesPersistedModelNativeRouteWhenLegacySourceIsUnavailable()
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            ContentModel contentModel = new ContentModel();
            FolderModel folderModel = new FolderModel($"Folder-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-content-{uniqueSuffix}"), contentModel);
            folderModel.Initialize(contentModel);

            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = $"Route-{uniqueSuffix}",
                Name = "Model Native Route",
            };
            routeModel.Initialize(folderModel);

            await SaveRouteModelAsync(routeModel, CancellationToken.None).ConfigureAwait(false);

            ImmutableArray<RouteModelHeader> routes = await RouteModelImportHandler.ExpandRouteModels(folderModel, CancellationToken.None).ConfigureAwait(false);

            RouteModelHeader preservedRoute = routes.Single(route => string.Equals(route.Id, routeModel.Id, StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(routeModel.Name, preservedRoute.Name);
            Assert.IsFalse(RouteModelImportHandler.TryGetSourceFolderName(preservedRoute, out _));
        }

        [TestMethod]
        public async Task ExpandRouteModelsPreservesPersistedSourceBackedRouteWhenSourceIsUnavailable()
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            ContentModel contentModel = new ContentModel();
            FolderModel folderModel = new FolderModel($"Folder-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-content-{uniqueSuffix}"), contentModel);
            folderModel.Initialize(contentModel);

            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = $"Route-SourceBacked-{uniqueSuffix}",
                Name = "Persisted Source Backed Route",
                Tags = new Dictionary<string, string>
                {
                    { RouteModelImportHandler.SourceNameKey, $"MissingRoute-{uniqueSuffix}" },
                }.ToImmutableDictionary(),
            };
            routeModel.Initialize(folderModel);

            await SaveRouteModelAsync(routeModel, CancellationToken.None).ConfigureAwait(false);

            ImmutableArray<RouteModelHeader> routes = await RouteModelImportHandler.ExpandRouteModels(folderModel, CancellationToken.None).ConfigureAwait(false);

            RouteModelHeader preservedRoute = routes.Single(route => string.Equals(route.Id, routeModel.Id, StringComparison.OrdinalIgnoreCase));
            Assert.IsTrue(RouteModelImportHandler.TryGetSourceFolderName(preservedRoute, out string sourceFolderName));
            Assert.AreEqual($"MissingRoute-{uniqueSuffix}", sourceFolderName);
            Assert.IsFalse(RouteModelImportHandler.HasResolvableSourceRoute(preservedRoute, sourceFolderName));
        }

        [TestMethod]
        public async Task ExpandFolderModelsPreservesConfiguredFolderWhenNotPresentInLegacyDiscovery()
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            ContentModel contentModel = new ContentModel();
            FolderModel configuredFolder = new FolderModel($"Configured-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-configured-{uniqueSuffix}"), contentModel);

            contentModel = contentModel with
            {
                ContentFolders = ImmutableArray.Create(configuredFolder),
            };
            contentModel.Initialize(null);

            ImmutableArray<FolderModel> refreshedFolders = await FolderModelImportHandler.ExpandFolderModels(contentModel, CancellationToken.None).ConfigureAwait(false);

            Assert.IsTrue(refreshedFolders.Any(folder => string.Equals(folder.Id, configuredFolder.Id, StringComparison.OrdinalIgnoreCase)));
        }

        [TestMethod]
        public void MergeFoldersForRefreshPreservesConfiguredAndAddsMissingLegacyFolders()
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            string sharedPath = Path.Combine(Path.GetTempPath(), $"fts-shared-{uniqueSuffix}");

            ContentModel contentModel = new ContentModel();
            FolderModel configuredSharedFolder = new FolderModel($"ConfiguredShared-{uniqueSuffix}", sharedPath, contentModel);
            FolderModel configuredOnlyFolder = new FolderModel($"ConfiguredOnly-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-configured-only-{uniqueSuffix}"), contentModel);

            contentModel = contentModel with
            {
                ContentFolders = ImmutableArray.Create(configuredSharedFolder, configuredOnlyFolder),
            };
            contentModel.Initialize(null);

            FolderModel legacySharedFolder = new FolderModel($"LegacyShared-{uniqueSuffix}", sharedPath, contentModel);
            FolderModel legacyOnlyFolder = new FolderModel($"LegacyOnly-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-legacy-only-{uniqueSuffix}"), contentModel);

            ImmutableArray<FolderModel> mergedFolders = FolderModelImportHandler.MergeFoldersForRefresh(contentModel, ImmutableArray.Create(legacySharedFolder, legacyOnlyFolder));

            Assert.HasCount(3, mergedFolders);
            Assert.IsTrue(mergedFolders.Any(folder => string.Equals(folder.Id, configuredSharedFolder.Id, StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(mergedFolders.Any(folder => string.Equals(folder.Id, configuredOnlyFolder.Id, StringComparison.OrdinalIgnoreCase)));
            Assert.IsTrue(mergedFolders.Any(folder => string.Equals(folder.Id, legacyOnlyFolder.Id, StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(mergedFolders.Any(folder => string.Equals(folder.Id, legacySharedFolder.Id, StringComparison.OrdinalIgnoreCase)));
        }

        private static Task<FolderModel> RefreshFolder(FolderModel folder, bool refresh, ILogger logger)
        {
            // Exercise the registered folder without discovering real installations from the registry.
            MethodInfo method = typeof(ContentModelConverter).GetMethod(nameof(ContentModelConverter.ConvertContent),
                BindingFlags.Static | BindingFlags.NonPublic, [typeof(FolderModel), typeof(bool), typeof(ILogger), typeof(CancellationToken)]);
            return method.CreateDelegate<Func<FolderModel, bool, ILogger, CancellationToken, Task<FolderModel>>>()(folder, refresh, logger, CancellationToken.None);
        }

        private sealed class TemporaryRoute : IDisposable
        {
            private readonly string root = Path.Combine(Path.GetTempPath(), $"fts-route-refresh-{Guid.NewGuid():N}");
            private readonly string sourceFolder;
            public FolderModel Folder { get; }
            public static string RouteId => "DeclaredRoute";
            public static string SourceName => "SourceDirectory";
            public static string DatabaseKey => "DatabaseBaseName";

            public TemporaryRoute()
            {
                sourceFolder = Path.Combine(root, "Routes", SourceName);
                Directory.CreateDirectory(sourceFolder);
                Directory.CreateDirectory(Path.Combine(root, "Global"));
                Folder = new FolderModel(Path.GetFileName(root), root, new ContentModel()) { Version = "0.0.0" };
            }

            public void WriteSource(string name, string description, int length)
            {
                File.WriteAllText(Path.Combine(sourceFolder, "definition.trk"), $"""
                    SIMISA@@@@@@@@@@JINX0r0t______
                    Tr_RouteFile ( RouteID ( {RouteId} ) FileName ( {DatabaseKey} ) Name ( "{name}" ) Description ( "{description}" ) RouteStart ( 0 0 0 0 )
                        Environment (
                            SpringClear ( clear.env ) SpringRain ( rain.env ) SpringSnow ( snow.env )
                            SummerClear ( clear.env ) SummerRain ( rain.env ) SummerSnow ( snow.env )
                            AutumnClear ( clear.env ) AutumnRain ( rain.env ) AutumnSnow ( snow.env )
                            WinterClear ( clear.env ) WinterRain ( rain.env ) WinterSnow ( snow.env )
                        )
                    )
                    """);
                File.WriteAllText(Path.Combine(sourceFolder, $"{DatabaseKey}.tdb"), """
                    SIMISA@@@@@@@@@@JINX0T0t______
                    TrackDB (
                        TrackNodes ( 2
                            TrackNode ( 1 TrEndNode ( 0 ) UiD ( 0 0 1 0 0 0 0 0 0 0 0 0 ) TrPins ( 1 0 TrPin ( 2 0 ) ) )
                            TrackNode ( 2 TrEndNode ( 0 ) UiD ( 0 0 2 0 0 0 25 0 0 0 0 0 ) TrPins ( 1 0 TrPin ( 1 0 ) ) )
                        )
                        TrItemTable ( 0 )
                    )
                    """);
                File.WriteAllText(Path.Combine(root, "Global", "tsection.dat"), $"""
                    SIMISA@@@@@@@@@@JINX0T0t______
                    TrackSections ( 2 TrackSection ( 1 SectionSize ( 1.435 {length} ) ) )
                    TrackShapes ( 0 )
                    """);
            }

            public void Dispose() => Directory.Delete(root, recursive: true);
        }

        private static void AssertRouteLog(CapturingLogger logger, LogLevel level, int eventId, string folderId, string routeId)
        {
            (LogLevel Level, EventId EventId, string RouteId, ImmutableArray<string> Scopes) entry = logger.Entries.Single(entry => entry.EventId.Id == eventId);
            Assert.AreEqual(level, entry.Level);
            Assert.AreEqual(routeId, entry.RouteId);
            Assert.AreSequenceEqual(new[] { $"Import folder={folderId}", $"Import route={routeId}" }, entry.Scopes.ToArray());
        }

        private sealed class CapturingLogger : ILogger
        {
            private readonly LoggerExternalScopeProvider scopes = new LoggerExternalScopeProvider();

            internal ConcurrentQueue<(LogLevel Level, EventId EventId, string RouteId, ImmutableArray<string> Scopes)> Entries { get; } = new();

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => scopes.Push(state);

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                IEnumerable<KeyValuePair<string, object>> properties = Assert.IsInstanceOfType<IEnumerable<KeyValuePair<string, object>>>(state);
                string routeId = Assert.IsInstanceOfType<string>(properties.Single(property => property.Key == "RouteId").Value);
                ImmutableArray<string>.Builder activeScopes = ImmutableArray.CreateBuilder<string>();
                scopes.ForEachScope(static (scope, destination) => destination.Add(scope?.ToString()), activeScopes);
                Entries.Enqueue((logLevel, eventId, routeId, activeScopes.ToImmutable()));
            }
        }

        private static async Task SaveRouteModelAsync(RouteModel routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            string targetFileName = ModelFileResolver<RouteModelHeader>.FilePath(routeModel) + FileNameExtensions.SaveFile;
            string targetDirectory = Path.GetDirectoryName(targetFileName) ?? throw new InvalidOperationException($"Unable to determine target directory for {targetFileName}.");
            _ = Directory.CreateDirectory(targetDirectory);

            using (FileStream saveFile = new FileStream(targetFileName, FileMode.Create, FileAccess.Write))
            {
                await MemoryPackSerializer.SerializeAsync(saveFile, routeModel, null, cancellationToken).ConfigureAwait(false);
                await saveFile.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        private static async Task<RouteModel> ReadPersistedRouteModelAsync(RouteModelHeader routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel, nameof(routeModel));

            string targetFileName = ModelFileResolver<RouteModelHeader>.FilePath(routeModel) + FileNameExtensions.SaveFile;

            using (FileStream readFile = new FileStream(targetFileName, FileMode.Open, FileAccess.Read))
            {
                return await MemoryPackSerializer.DeserializeAsync<RouteModel>(readFile, null, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
