using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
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

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models.Imported.Refresh
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RefreshMergeTests
    {
        [TestMethod]
        public async Task RebuildingKnownPreSplitCacheKeepsRegistrationsAndUsesRegeneratedRoute()
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                CancellationToken token = CancellationToken.None;
                source.WriteSource("Fresh import", "Current source", 10);
                ContentModel registered = new ContentModel(ImmutableArray.Create(source.Folder));
                await registered.UpdateFolderRegistrations(token).ConfigureAwait(false);
                RouteModel oldImport = new RouteModel(WorldLocation.None) { Id = TemporaryRoute.RouteId, Name = "Pre-split cached route" };
                await RouteModelHandler.Create(oldImport, source.Folder, token).ConfigureAwait(false);
                string oldModelFile = ModelFileResolver<RouteModelHeader>.FilePath(oldImport) + FileNameExtensions.SaveFile;
                string rootFile = ModelFileResolver<ContentModel>.FilePath(registered) + FileNameExtensions.SaveFile;
                string backupFolder = Path.Combine(Path.GetDirectoryName(oldModelFile), "..", $"Backup-{source.Folder.Id}");
                byte[] registrationBytes = await File.ReadAllBytesAsync(rootFile, token).ConfigureAwait(false);

                // Quarantine just this fixture's cached folder; the assembly's isolated store is shared by other tests.
                Directory.Move(Path.GetDirectoryName(oldModelFile), Path.GetFullPath(backupFolder));
                ContentModel restored = MemoryPackSerializer.Deserialize<ContentModel>(registrationBytes);
                await restored.UpdateFolderRegistrations(token).ConfigureAwait(false);
                await ContentModelConverter.RefreshFolders(restored.ContentFolders, null, token).ConfigureAwait(false);

                FolderModel restoredFolder = restored.ContentFolders.Single();
                Assert.AreEqual(source.Folder.ContentPath, restoredFolder.ContentPath);
                RouteModelHeader effective = (await RouteModelHandler.GetRoutes(restoredFolder, token).ConfigureAwait(false)).Single();
                Assert.IsTrue(effective.Imported);
                Assert.AreEqual("Fresh import", effective.Name);
                Assert.IsFalse(File.Exists(oldModelFile));
                Assert.IsTrue(File.Exists(Path.Combine(backupFolder, Path.GetFileName(oldModelFile))));
            }
        }

        [TestMethod]
        public async Task SourceRefreshUsesOnlyRequestedFoldersAndPreservesNativeSaves()
        {
            using (TemporaryRoute first = new TemporaryRoute())
            using (TemporaryRoute second = new TemporaryRoute())
            {
                CancellationToken token = CancellationToken.None;
                first.WriteSource("First import", "First", 10);
                second.WriteSource("Second import", "Second", 20);
                ContentModel registered = new ContentModel(ImmutableArray.Create(first.Folder, second.Folder)) { Version = "0.0.0" };
                await registered.UpdateFolderRegistrations(token).ConfigureAwait(false);
                string rootFile = ModelFileResolver<ContentModel>.FilePath(registered) + FileNameExtensions.SaveFile;
                string firstImport = ModelFileResolver<RouteModelHeader>.FilePath(TemporaryRoute.RouteId, first.Folder) + FileNameExtensions.ImportedFile;
                string secondImport = ModelFileResolver<RouteModelHeader>.FilePath(TemporaryRoute.RouteId, second.Folder) + FileNameExtensions.ImportedFile;
                byte[] rootBefore = await File.ReadAllBytesAsync(rootFile, token).ConfigureAwait(false);
                Assert.AreEqual("0.0.0", MemoryPackSerializer.Deserialize<ContentModel>(rootBefore).Version);
                Assert.IsFalse(File.Exists(firstImport));
                Assert.IsFalse(File.Exists(secondImport));

                await ContentModelConverter.RefreshFolders(ImmutableArray.Create(first.Folder), null, token).ConfigureAwait(false);
                Assert.IsTrue(File.Exists(firstImport));
                Assert.IsFalse(File.Exists(secondImport));
                RouteModel authored = new RouteModel(WorldLocation.None) { Id = TemporaryRoute.RouteId, Name = "My route" };
                await RouteModelHandler.Create(authored, first.Folder, token).ConfigureAwait(false);
                string nativeFile = ModelFileResolver<RouteModelHeader>.FilePath(authored) + FileNameExtensions.SaveFile;
                byte[] nativeBefore = await File.ReadAllBytesAsync(nativeFile, token).ConfigureAwait(false);
                byte[] firstBefore = await File.ReadAllBytesAsync(firstImport, token).ConfigureAwait(false);
                first.WriteSource("First updated", "First", 11);

                await ContentModelConverter.RefreshFolders(ImmutableArray.Create(second.Folder), null, token).ConfigureAwait(false);
                Assert.IsTrue(File.Exists(secondImport));
                Assert.AreSequenceEqual(firstBefore, await File.ReadAllBytesAsync(firstImport, token).ConfigureAwait(false));

                byte[] secondBefore = await File.ReadAllBytesAsync(secondImport, token).ConfigureAwait(false);
                second.WriteSource("Second updated", "Second", 21);
                using (FileStream lockedImport = File.Open(firstImport, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Assert.ThrowsAsync<IOException>(() => ContentModelConverter.RefreshFolders([first.Folder], null, token)).ConfigureAwait(false);
                }
                Assert.AreSequenceEqual(firstBefore, await File.ReadAllBytesAsync(firstImport, token).ConfigureAwait(false));

                await ContentModelConverter.RefreshFolders([first.Folder], null, token).ConfigureAwait(false);
                Assert.AreEqual("First updated", MemoryPackSerializer.Deserialize<RouteModel>(await File.ReadAllBytesAsync(firstImport, token).ConfigureAwait(false)).Name);
                Assert.AreSequenceEqual(secondBefore, await File.ReadAllBytesAsync(secondImport, token).ConfigureAwait(false));

                File.Delete(secondImport);
                await ContentModelConverter.RefreshFolders(registered.ContentFolders, null, token).ConfigureAwait(false);
                Assert.AreEqual("First updated", MemoryPackSerializer.Deserialize<RouteModel>(await File.ReadAllBytesAsync(firstImport, token).ConfigureAwait(false)).Name);
                Assert.AreEqual("Second updated", MemoryPackSerializer.Deserialize<RouteModel>(await File.ReadAllBytesAsync(secondImport, token).ConfigureAwait(false)).Name);
                Assert.AreEqual("My route", (await RouteModelHandler.GetRoutes(first.Folder, token).ConfigureAwait(false)).Single().Name);
                Assert.AreSequenceEqual(nativeBefore, await File.ReadAllBytesAsync(nativeFile, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(rootBefore, await File.ReadAllBytesAsync(rootFile, token).ConfigureAwait(false));
            }
        }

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
        public async Task ConvertContentWithoutRefreshLeavesCurrentContentUnchanged()
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                source.WriteSource("Fresh import", "Current source", 10);
                ContentModel current = new ContentModel(ImmutableArray.Create(source.Folder)) { Version = VersionInfo.Version };
                string importFile = ModelFileResolver<RouteModelHeader>.FilePath(TemporaryRoute.RouteId, source.Folder) + FileNameExtensions.ImportedFile;

                ContentModel result = await ContentModelConverter.ConvertContent(current, false, CancellationToken.None).ConfigureAwait(false);

                Assert.AreSame(current, result);
                Assert.IsFalse(File.Exists(importFile));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RefreshRegeneratesRouteWithoutReadingAuthoredPath(bool sourceChanged)
        {
            using (TemporaryRoute source = new TemporaryRoute())
            {
                source.WriteSource("Original import", "Original description", 10);
                await RefreshFolder(source.Folder).ConfigureAwait(false);
                RouteModel initial = await RouteModelHandler.GetExtended(TemporaryRoute.RouteId, source.Folder, CancellationToken.None).ConfigureAwait(false);
                Assert.IsTrue(initial.Imported);
                Assert.AreEqual("Original import", initial.Name);
                Assert.AreEqual(10f, (await initial.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false)).TrackSections[1].Length);

                PathModel path = await PathModelHandler.UpdatePath(new PathModel { Id = "Authored", Name = "Authored path" }, initial, CancellationToken.None).ConfigureAwait(false);
                string pathFile = ModelFileResolver<PathModelHeader>.FilePath(path) + FileNameExtensions.SaveFile;
                string routeFile = ModelFileResolver<RouteModelHeader>.FilePath(initial) + FileNameExtensions.ImportedFile;
                string trackFile = ModelFileResolver<TrackModel>.FilePath(TemporaryRoute.RouteId, initial) + FileNameExtensions.SaveFile;
                byte[] pathBefore = await File.ReadAllBytesAsync(pathFile).ConfigureAwait(false);
                Assert.IsTrue(File.Exists(routeFile));
                Assert.IsTrue(File.Exists(trackFile));
                File.Delete(routeFile);
                File.Delete(trackFile);

                string expectedName = sourceChanged ? "Refreshed import" : "Original import";
                string expectedDescription = sourceChanged ? "Refreshed description" : "Original description";
                int expectedSectionLength = sourceChanged ? 25 : 10;
                if (sourceChanged)
                    source.WriteSource(expectedName, expectedDescription, expectedSectionLength);

                using (FileStream pathLock = File.Open(pathFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    await RefreshFolder(source.Folder).ConfigureAwait(false);
                }
                Assert.AreSequenceEqual(pathBefore, await File.ReadAllBytesAsync(pathFile).ConfigureAwait(false));
                Assert.IsTrue(File.Exists(routeFile));
                Assert.IsTrue(File.Exists(trackFile));
                RouteModelHeader listed = (await RouteModelHandler.GetRoutes(source.Folder, CancellationToken.None).ConfigureAwait(false)).Single();
                RouteModel effective = await RouteModelHandler.GetExtended(listed, CancellationToken.None).ConfigureAwait(false);
                Assert.IsTrue(listed.Imported);
                Assert.AreEqual(expectedName, listed.Name);
                Assert.AreEqual(expectedName, effective.Name);
                Assert.AreEqual(expectedDescription, effective.Description);
                Assert.AreEqual(TemporaryRoute.DatabaseKey, effective.RouteKey);
                TrackSectionModel sections = await effective.GetTrackSectionModel(CancellationToken.None).ConfigureAwait(false);
                Assert.AreEqual((float)expectedSectionLength, sections.TrackSections[1].Length);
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
                    await RefreshFolder(source.Folder).ConfigureAwait(false);
                }
                Assert.AreSequenceEqual(before, await File.ReadAllBytesAsync(protectedFile).ConfigureAwait(false));
                Assert.IsTrue(File.Exists(trackFile));
                Assert.IsTrue(File.Exists(routeModelPath + FileNameExtensions.ImportedFile));
                ImmutableArray<RouteModelHeader> routes = await RouteModelHandler.GetRoutes(source.Folder, CancellationToken.None).ConfigureAwait(false);
                Assert.HasCount(2, routes);
                RouteModelHeader preserved = routes.Single(route => route.Id == unrelated.Id);
                Assert.AreEqual(unrelated.Name, preserved.Name);
                Assert.IsFalse(preserved.Imported);
                Assert.AreEqual(unrelated.Version, preserved.Version);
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
        [DataRow(false)]
        [DataRow(true)]
        public async Task RefreshLeavesOutdatedSavedRouteUnchangedWithoutLegacySource(bool sourceBacked)
        {
            string uniqueSuffix = Guid.NewGuid().ToString("N");
            ContentModel contentModel = new ContentModel();
            FolderModel folderModel = new FolderModel($"Folder-{uniqueSuffix}", Path.Combine(Path.GetTempPath(), $"fts-content-{uniqueSuffix}"), contentModel) { Version = "0.0.0" };
            folderModel.Initialize(contentModel);

            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = $"Route-Extended-{uniqueSuffix}",
                Name = "Extended Model Native Route",
                Version = "0.0.0",
                RouteKey = "ExtendedRouteKey",
                Settings = ImmutableDictionary<string, string>.Empty.Add("SampleSetting", "SampleValue"),
                Tags = sourceBacked ? ImmutableDictionary<string, string>.Empty.Add(RouteModelImportHandler.SourceNameKey, "MissingRoute") : null,
            };
            routeModel.Initialize(folderModel);

            await SaveRouteModelAsync(routeModel, CancellationToken.None).ConfigureAwait(false);
            string routePath = ModelFileResolver<RouteModelHeader>.FilePath(routeModel);
            string savedFile = routePath + FileNameExtensions.SaveFile;
            byte[] before = await File.ReadAllBytesAsync(savedFile).ConfigureAwait(false);

            await RefreshFolder(folderModel).ConfigureAwait(false);

            Assert.AreSequenceEqual(before, await File.ReadAllBytesAsync(savedFile).ConfigureAwait(false));
            Assert.IsFalse(File.Exists(routePath + FileNameExtensions.ImportedFile));
            Assert.IsEmpty(await RouteModelImportHandler.ExpandRouteModels(folderModel, CancellationToken.None).ConfigureAwait(false));
            RouteModelHeader listed = (await RouteModelHandler.GetRoutes(folderModel, CancellationToken.None).ConfigureAwait(false)).Single();
            Assert.AreEqual(routeModel.Id, listed.Id);
            RouteModel reopened = await RouteModelHandler.GetExtended(listed, CancellationToken.None).ConfigureAwait(false);
            Assert.IsNotNull(reopened);
            Assert.IsFalse(reopened.Imported);
            Assert.AreEqual(routeModel.Version, reopened.Version);
            Assert.AreEqual(routeModel.RouteKey, reopened.RouteKey);
            Assert.AreEqual("SampleValue", reopened.Settings["SampleSetting"]);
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

        private static Task RefreshFolder(FolderModel folder) =>
            ContentModelConverter.RefreshFolders(ImmutableArray.Create(folder), null, CancellationToken.None);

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

    }
}
