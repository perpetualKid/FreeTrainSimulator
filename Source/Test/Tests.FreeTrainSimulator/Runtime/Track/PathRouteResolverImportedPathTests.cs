using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.PathEditing;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.Formats.Msts.Files;

namespace Tests.FreeTrainSimulator.Runtime.Track
{
    /// <summary>
    /// Regression tests for resolving imported MSTS path models.
    /// </summary>
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class PathRouteResolverImportedPathTests
    {
        /// <summary>
        /// Verifies that an imported MSTS passing path preserves authored links used by the resolver.
        /// </summary>
        [TestMethod]
        public async Task ResolveWhenImportedPathHasPassingBranchRecognizesMainRejoin()
        {
            string contentRoot = CreateContentRoot();
            string routeName = "Route" + Guid.NewGuid().ToString("N");
            string pathId = "ImportedPassing" + Guid.NewGuid().ToString("N");
            CreatePathFile(contentRoot, routeName, pathId,
                """
                        TrPathNode ( 00000000 1 2 0 )
                        TrPathNode ( 00000000 3 4294967295 1 )
                        TrPathNode ( 00000004 4294967295 3 2 )
                        TrPathNode ( 00000000 4294967295 4294967295 3 )
                """);

            FolderModel folderModel = new FolderModel("Folder" + Guid.NewGuid().ToString("N"), contentRoot, null);
            RouteModel routeModel = new RouteModel(new WorldLocation(new Tile(0, 0), Vector3.Zero))
            {
                Id = routeName,
                Name = routeName,
                Tags = ImmutableDictionary.Create<string, string>().Add(RouteModelImportHandler.SourceNameKey, routeName),
            };
            routeModel.Initialize(folderModel);

            ImmutableArray<PathModelHeader> importedPaths = await PathModelImportHandler.ExpandPathModels(routeModel, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel importedPath = importedPaths.OfType<PathModel>().Single(path => string.Equals(path.Id, pathId, StringComparison.OrdinalIgnoreCase));

            PathRouteResolution result = PathRouteResolver.Resolve(importedPath, null, TestContext.CancellationToken);

            Assert.HasCount(4, importedPath.PathNodes);
            Assert.AreEqual(1, importedPath.PathNodes[0].NextMainNode);
            Assert.AreEqual(2, importedPath.PathNodes[0].NextSidingNode);
            Assert.AreEqual(3, importedPath.PathNodes[2].NextSidingNode);
            Assert.HasCount(1, result.PassingRoutes);
            Assert.IsFalse(result.Diagnostics.Any(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.PassingBranchDoesNotRejoinMain));
        }

        [TestMethod]
        public async Task RefreshUpdatesImportWithoutReadingOrReplacingNativeOverride()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel route = CreateOwnershipRoute();
            const string id = "Hill.loop";
            string sourceFile = CreateOwnershipSource(route, id);
            PathModel imported = (PathModel)(await PathModelImportHandler.ExpandPathModels(route, token).ConfigureAwait(false)).Single();
            Assert.IsTrue(imported.Imported);
            Assert.IsTrue((await route.GetPaths(token).ConfigureAwait(false)).Single().Imported);
            ImmutableArray<PathModelHeader> validated = await new TrainPathToolingContext(route, true, null).ValidateAllPaths().ConfigureAwait(false);
            Assert.AreEqual(PathValidationState.Valid, validated.Single().ValidationState);
            Assert.AreEqual(PathValidationState.Valid, (await route.GetPaths(token).ConfigureAwait(false)).Single().ValidationState);
            Assert.IsFalse(File.Exists(ModelFileResolver<PathModelHeader>.NativePath(imported.Id, route)));
            string initialSource = await File.ReadAllTextAsync(sourceFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(sourceFile, initialSource.Replace("Imported Passing", "Updated Import", StringComparison.Ordinal), token).ConfigureAwait(false);
            _ = await PathModelImportHandler.ExpandPathModels(route, token).ConfigureAwait(false);
            Assert.AreEqual("Updated Import", (await route.PathModelUncached(id, token).ConfigureAwait(false)).Name);

            PathModel edited = imported with { Name = "Toolbox edit", Imported = false };
            PathModel authored = await route.Save(edited, token).ConfigureAwait(false);
            Assert.IsFalse(authored.Imported);
            Assert.IsTrue(imported.Imported);
            string nativeFile = ModelFileResolver<PathModelHeader>.NativePath(authored.Id, route);
            byte[] nativeBytes = await File.ReadAllBytesAsync(nativeFile, token).ConfigureAwait(false);
            _ = await route.GetPaths(token).ConfigureAwait(false);
            await File.WriteAllTextAsync(sourceFile, initialSource.Replace("Imported Passing", "Refreshed Again", StringComparison.Ordinal), token).ConfigureAwait(false);
            using (FileStream locked = new FileStream(nativeFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                PathModelHeader refreshed = (await PathModelImportHandler.ExpandPathModels(route, token).ConfigureAwait(false)).Single();
                Assert.AreEqual("Refreshed Again", refreshed.Name);
            }
            Assert.AreSequenceEqual(nativeBytes, await File.ReadAllBytesAsync(nativeFile, token).ConfigureAwait(false));
            Assert.AreEqual("Toolbox edit", (await route.GetPaths(token).ConfigureAwait(false)).Single().Name);
            Assert.AreEqual("Toolbox edit", (await imported.GetExtended(token).ConfigureAwait(false)).Name);
            Assert.AreEqual("Toolbox edit", (await route.PathModelUncached(id, token).ConfigureAwait(false)).Name);
            string importedFile = ModelFileResolver<PathModelHeader>.ImportedPath(imported.Id, route);
            PathModel refreshedOnDisk = await ContentHandlerBase<PathModelHeader>.FromFile<PathModel, RouteModelHeader>(
                importedFile, route, token, resolveName: false).ConfigureAwait(false);
            Assert.AreEqual("Refreshed Again", refreshedOnDisk.Name);
        }

        [TestMethod]
        public async Task RefreshRetainsCopiedImportWithoutSourceAndDoesNotBypassUnreadableOverride()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel sourceRoute = CreateOwnershipRoute();
            const string id = "Hill.loop";
            _ = CreateOwnershipSource(sourceRoute, id);
            PathModel imported = (PathModel)(await PathModelImportHandler.ExpandPathModels(sourceRoute, token).ConfigureAwait(false)).Single();

            RouteModel destination = CreateOwnershipRoute();
            string folder = ModelFileResolver<PathModelHeader>.FolderPath(destination);
            _ = Directory.CreateDirectory(folder);
            string copiedFile = Path.Combine(folder, "Hill.loop.path.import");
            File.Copy(ModelFileResolver<PathModelHeader>.ImportedPath(imported.Id, sourceRoute), copiedFile);
            File.Copy(copiedFile, copiedFile + ".bak");
            byte[] copiedBytes = await File.ReadAllBytesAsync(copiedFile, token).ConfigureAwait(false);
            Assert.IsEmpty(await PathModelImportHandler.ExpandPathModels(destination, token).ConfigureAwait(false));
            PathModelHeader copied = (await destination.GetPaths(token).ConfigureAwait(false)).Single();
            Assert.AreEqual(id, copied.Id);
            PathModel opened = await destination.PathModelUncached(id, token).ConfigureAwait(false);
            Assert.AreSame(destination, opened.Parent);
            Assert.IsTrue(opened.Imported);
            Assert.AreEqual(PathValidationState.NotValidated, opened.ValidationState);
            Assert.AreSequenceEqual(copiedBytes, await File.ReadAllBytesAsync(copiedFile, token).ConfigureAwait(false));

            const string caseVariant = "hILL.Loop";
            bool filesystemMatches = File.Exists(Path.Combine(folder, caseVariant + ".path.import"));
            Assert.AreEqual(filesystemMatches, destination.PathExists(caseVariant));
            Assert.AreEqual(filesystemMatches ? id : null, (await destination.PathModelUncached(caseVariant, token).ConfigureAwait(false))?.Id);

            string nativeFile = Path.Combine(folder, "Hill.loop.path.save");
            await File.WriteAllBytesAsync(nativeFile, [1], token).ConfigureAwait(false);
            Assert.IsTrue(destination.PathExists(id));
            Assert.IsEmpty(await destination.GetPaths(token).ConfigureAwait(false));
            _ = await Assert.ThrowsExactlyAsync<MemoryPack.MemoryPackSerializationException>(
                () => destination.PathModelUncached(id, token)).ConfigureAwait(false);
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ImportTrimsPathIdAndPrefersUnspacedSource(bool hasCleanSource)
        {
            RouteModel route = CreateOwnershipRoute();
            const string id = "Hill.loop";
            const string spacedId = "Hill.loop ";
            string original = CreateOwnershipSource(route, hasCleanSource ? id : "Other");
            string spaced = Path.Combine(Path.GetDirectoryName(original), spacedId + ".pat");
            File.Move(original, spaced);
            if (hasCleanSource)
                _ = CreateOwnershipSource(route, id);
            File.Copy(spaced, spaced + ".bak");

            CancellationToken token = TestContext.CancellationToken;
            PathModelHeader imported = (await PathModelImportHandler.ExpandPathModels(route, token).ConfigureAwait(false)).Single();
            Assert.AreEqual(id, imported.Id);
            Assert.AreEqual(hasCleanSource ? id : spacedId, imported.Tags[PathModelImportHandler.SourceNameKey]);

            _ = await PathModelImportHandler.ExpandPathModels(route, token).ConfigureAwait(false);
            PathModel reloaded = await route.PathModelUncached(id, token).ConfigureAwait(false);
            Assert.AreEqual(imported.Tags[PathModelImportHandler.SourceNameKey], reloaded.Tags[PathModelImportHandler.SourceNameKey]);
        }

        private static RouteModel CreateOwnershipRoute()
        {
            string routeId = "Route" + Guid.NewGuid().ToString("N");
            RouteModel route = new RouteModel(new WorldLocation(new Tile(0, 0), Vector3.Zero))
            {
                Id = routeId,
                Name = routeId,
                Tags = ImmutableDictionary<string, string>.Empty.Add(RouteModelImportHandler.SourceNameKey, routeId),
            };
            route.Initialize(new FolderModel("Folder" + Guid.NewGuid().ToString("N"), CreateContentRoot(), null));
            return route;
        }

        private static string CreateOwnershipSource(RouteModel route, string id) => CreatePathFile(route.Parent.ContentPath, route.Id, id,
            """
                    TrPathNode ( 00000000 1 4294967295 0 )
                    TrPathNode ( 00000000 2 4294967295 1 )
                    TrPathNode ( 00000000 3 4294967295 2 )
                    TrPathNode ( 00000000 4294967295 4294967295 3 )
            """);

        /// <summary>
        /// Verifies that an imported MSTS passing path that does not rejoin the main path is reported.
        /// </summary>
        [TestMethod]
        public async Task ResolveWhenImportedPathPassingBranchDoesNotRejoinMainReportsDiagnostic()
        {
            string contentRoot = CreateContentRoot();
            string routeName = "Route" + Guid.NewGuid().ToString("N");
            string pathId = "ImportedBrokenPassing" + Guid.NewGuid().ToString("N");
            CreatePathFile(contentRoot, routeName, pathId,
                """
                        TrPathNode ( 00000000 1 2 0 )
                        TrPathNode ( 00000000 3 4294967295 1 )
                        TrPathNode ( 00000004 4294967295 4294967295 2 )
                        TrPathNode ( 00000000 4294967295 4294967295 3 )
                """);

            FolderModel folderModel = new FolderModel("Folder" + Guid.NewGuid().ToString("N"), contentRoot, null);
            RouteModel routeModel = new RouteModel(new WorldLocation(new Tile(0, 0), Vector3.Zero))
            {
                Id = routeName,
                Name = routeName,
                Tags = ImmutableDictionary.Create<string, string>().Add(RouteModelImportHandler.SourceNameKey, routeName),
            };
            routeModel.Initialize(folderModel);

            ImmutableArray<PathModelHeader> importedPaths = await PathModelImportHandler.ExpandPathModels(routeModel, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel importedPath = importedPaths.OfType<PathModel>().Single(path => string.Equals(path.Id, pathId, StringComparison.OrdinalIgnoreCase));

            PathRouteResolution result = PathRouteResolver.Resolve(importedPath, null, TestContext.CancellationToken);

            Assert.AreEqual(-1, importedPath.PathNodes[2].NextSidingNode);
            Assert.IsTrue(result.Diagnostics.Any(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.PassingBranchDoesNotRejoinMain && diagnostic.FromNodeIndex == 0 && diagnostic.ToNodeIndex == 2));
        }

        [TestMethod]
        public async Task SaveWhenImportedPathHasDisconnectedTerminalNodeRefusesNormalizationAndPreservesNativeModel()
        {
            string contentRoot = CreateContentRoot();
            string routeName = "Route" + Guid.NewGuid().ToString("N");
            string pathId = "ImportedDisconnected" + Guid.NewGuid().ToString("N");
            string pathFile = CreatePathFile(contentRoot, routeName, pathId,
                """
                        TrPathNode ( 00000000 1 4294967295 0 )
                        TrPathNode ( 00000000 3 4294967295 1 )
                        TrPathNode ( 00000000 4294967295 4294967295 2 )
                        TrPathNode ( 00000000 4294967295 4294967295 3 )
                """);
            string sourceContent = await File.ReadAllTextAsync(pathFile, CancellationToken.None).ConfigureAwait(false);
            FolderModel folderModel = new FolderModel("Folder" + Guid.NewGuid().ToString("N"), contentRoot, null);
            RouteModel routeModel = new RouteModel(new WorldLocation(new Tile(0, 0), Vector3.Zero))
            {
                Id = routeName,
                Name = routeName,
                Tags = ImmutableDictionary.Create<string, string>().Add(RouteModelImportHandler.SourceNameKey, routeName),
            };
            routeModel.Initialize(folderModel);
            ImmutableArray<PathModelHeader> importedPaths = await PathModelImportHandler.ExpandPathModels(routeModel, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel importedPath = importedPaths.OfType<PathModel>().Single(path => string.Equals(path.Id, pathId, StringComparison.OrdinalIgnoreCase));
            ImmutableArray<PathNode> importedNodes = importedPath.PathNodes;

            PathPersistenceValidationResult result = await PathEditor.SaveValidatedPath(importedPath, routeModel, null,
                TestContext.CancellationToken).ConfigureAwait(false);

            PathModelHeader reloadedHeader = (await routeModel.GetPaths(CancellationToken.None).ConfigureAwait(false)).Single(path => path.Id == pathId);
            PathModel reloaded = await reloadedHeader.GetExtended(CancellationToken.None).ConfigureAwait(false);
            Assert.IsFalse(result.PersistenceAllowed);
            Assert.AreEqual(PathRouteDiagnosticCode.UnreachableNode, result.HighestActionableDiagnostic?.Code);
            Assert.Contains("Connect the node to the main or passing path, or remove it.", result.FailureMessage);
            Assert.AreSequenceEqual(importedNodes, reloaded.PathNodes);
            Assert.AreEqual(sourceContent, await File.ReadAllTextAsync(pathFile, CancellationToken.None).ConfigureAwait(false));
        }

        /// <summary>
        /// Preserves canonical source flags through parsing, native import, and reload without rewriting the source.
        /// </summary>
        [TestMethod]
        [DataRow(0, 0x00000001u, PathNodeType.Start | PathNodeType.Reversal, 1, 1)]
        [DataRow(0, 0x00000002u, PathNodeType.Start | PathNodeType.Wait, 1, 1)]
        [DataRow(0, 0x00000003u, PathNodeType.Start | PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(0, 0x001E0001u, PathNodeType.Start | PathNodeType.Reversal, 1, 1)]
        [DataRow(0, 0x001E0002u, PathNodeType.Start | PathNodeType.Wait, 1, 1)]
        [DataRow(0, 0x001E0003u, PathNodeType.Start | PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(1, 0x00000001u, PathNodeType.Reversal, 1, 1)]
        [DataRow(1, 0x00000002u, PathNodeType.Wait, 1, 1)]
        [DataRow(1, 0x00000003u, PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(1, 0x001E0001u, PathNodeType.Reversal, 1, 1)]
        [DataRow(1, 0x001E0002u, PathNodeType.Wait, 1, 1)]
        [DataRow(1, 0x001E0003u, PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(3, 0x00000001u, PathNodeType.End | PathNodeType.Reversal, 1, 1)]
        [DataRow(3, 0x00000002u, PathNodeType.End | PathNodeType.Wait, 1, 1)]
        [DataRow(3, 0x00000003u, PathNodeType.End | PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(3, 0x001E0001u, PathNodeType.End | PathNodeType.Reversal, 1, 1)]
        [DataRow(3, 0x001E0002u, PathNodeType.End | PathNodeType.Wait, 1, 1)]
        [DataRow(3, 0x001E0003u, PathNodeType.End | PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(0, 0x00000003u, PathNodeType.Start | PathNodeType.Wait | PathNodeType.Reversal | PathNodeType.Junction | PathNodeType.Invalid, 2, 8)]
        [DataRow(1, 0x00000002u, PathNodeType.Wait | PathNodeType.Junction, 2, 0)]
        [DataRow(1, 0x00000001u, PathNodeType.Reversal | PathNodeType.Junction | PathNodeType.Invalid, 2, 9)]
        [DataRow(1, 0x00000003u, PathNodeType.Wait | PathNodeType.Reversal | PathNodeType.Invalid, 1, 12)]
        [DataRow(3, 0x001E0002u, PathNodeType.End | PathNodeType.Wait | PathNodeType.Junction | PathNodeType.Invalid, 2, 13)]
        [DataRow(1, 0x001E0000u, PathNodeType.None, 1, 1)]
        [DataRow(1, 0x001EFFFCu, PathNodeType.Via, 1, 1)]
        [DataRow(1, 0x0000FFF8u, PathNodeType.None, 1, 1)]
        [DataRow(1, 0x001EFFFFu, PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(1, 0x00000005u, PathNodeType.Reversal, 1, 1)]
        [DataRow(1, 0x00000006u, PathNodeType.Wait, 1, 1)]
        [DataRow(1, 0x00000007u, PathNodeType.Wait | PathNodeType.Reversal, 1, 1)]
        [DataRow(0, 0x00000004u, PathNodeType.Start, 1, 1)]
        [DataRow(3, 0x00000004u, PathNodeType.End, 1, 1)]
        public async Task ImportWhenSourceHasKnownFlagsThenParserImportAndReloadAgree(int eventIndex, uint sourceFlags,
            PathNodeType expectedType, int junctionFlag, int invalidFlag)
        {
            string contentRoot = CreateContentRoot();
            string routeName = "Route" + Guid.NewGuid().ToString("N");
            string pathId = "ImportedEvents" + Guid.NewGuid().ToString("N");
            string dataPoints = string.Join(Environment.NewLine, Enumerable.Range(0, 4).Select(index =>
                $"    TrackPDP ( 0 0 {index * 50} 0 0 {(index == eventIndex ? junctionFlag : 1)} {(index == eventIndex ? invalidFlag : 1)} )"));
            string nodes = string.Join(Environment.NewLine, Enumerable.Range(0, 4).Select(index =>
                $"        TrPathNode ( {(index == eventIndex ? sourceFlags : index is 1 or 2 ? 4u : 0u):X8} {(index == 3 ? uint.MaxValue : (uint)(index + 1))} {(index == 0 ? 2u : uint.MaxValue)} {index} )"));
            string sourceFile = CreatePathFile(contentRoot, routeName, pathId, dataPoints, nodes);
            byte[] sourceBytes = await File.ReadAllBytesAsync(sourceFile, TestContext.CancellationToken).ConfigureAwait(false);
            PathFile source = new PathFile(sourceFile);
            FolderModel folder = new FolderModel("Folder" + Guid.NewGuid().ToString("N"), contentRoot, null);
            RouteModel route = new RouteModel(WorldLocation.None)
            {
                Id = routeName,
                Tags = ImmutableDictionary<string, string>.Empty.Add(RouteModelImportHandler.SourceNameKey, routeName),
            };
            route.Initialize(folder);

            PathModel imported = (await PathModelImportHandler.ExpandPathModels(route, TestContext.CancellationToken).ConfigureAwait(false)).OfType<PathModel>().Single();
            PathModel reloaded = await route.PathModelUncached(pathId, TestContext.CancellationToken).ConfigureAwait(false);

            Assert.HasCount(4, source.PathNodes);
            Assert.HasCount(4, imported.PathNodes);
            for (int index = 0; index < source.PathNodes.Count; index++)
            {
                PathNodeType expected = index == eventIndex ? expectedType : index == 0 ? PathNodeType.Start
                    : index == 3 ? PathNodeType.End : PathNodeType.Via;
                Assert.AreEqual(expected, source.PathNodes[index].NodeType, $"Parsed flags at {index}");
                Assert.AreEqual(source.PathNodes[index].NodeType, imported.PathNodes[index].NodeType, $"Imported flags at {index}");
                Assert.AreEqual(source.PathNodes[index].Location, imported.PathNodes[index].Location);
                Assert.AreEqual(source.PathNodes[index].NextMainNode, imported.PathNodes[index].NextMainNode);
                Assert.AreEqual(source.PathNodes[index].NextSidingNode, imported.PathNodes[index].NextSidingNode);
                int waitTime = index == eventIndex ? (int)(sourceFlags >> 16) : 0;
                Assert.AreEqual(waitTime, source.PathNodes[index].WaitTime);
                Assert.AreEqual(waitTime > 0 ? (int?)waitTime : null, imported.PathNodes[index].WaitInfo == null
                    ? null : PathWaitOperationCodec.GetMstsWaitCode(imported.PathNodes[index].WaitInfo));
            }
            Assert.AreSequenceEqual(imported.PathNodes, reloaded.PathNodes);
            Assert.AreSequenceEqual(sourceBytes, await File.ReadAllBytesAsync(sourceFile, TestContext.CancellationToken).ConfigureAwait(false));
        }

        private static string CreateContentRoot()
        {
            string contentRoot = Path.Combine(Path.GetTempPath(), "FreeTrainSimulator", "ImportedPathTests", Guid.NewGuid().ToString("N"));
            _ = Directory.CreateDirectory(contentRoot);
            return contentRoot;
        }

        private static string CreatePathFile(string contentRoot, string routeName, string pathId, string pathNodes)
        {
            return CreatePathFile(contentRoot, routeName, pathId,
                """
                    TrackPDP ( 0 0 0 0 0 1 1 )
                    TrackPDP ( 0 0 100 0 0 2 0 )
                    TrackPDP ( 0 0 100 0 100 1 1 )
                    TrackPDP ( 0 0 200 0 0 1 1 )
                """, pathNodes);
        }

        private static string CreatePathFile(string contentRoot, string routeName, string pathId, string pathDataPoints, string pathNodes)
        {
            string pathsFolder = Path.Combine(contentRoot, "Routes", routeName, "Paths");
            _ = Directory.CreateDirectory(pathsFolder);
            string pathFile = Path.Combine(pathsFolder, pathId + ".pat");
            File.WriteAllText(pathFile,
                $"""
                SIMISA@@@@@@@@@@JINX0P0t______

                Serial ( 1 )
                TrackPDPs (
                {pathDataPoints}
                )
                TrackPath (
                    TrPathName ( {pathId} )
                    Name ( "Imported Passing" )
                    TrPathStart ( Start )
                    TrPathEnd ( End )
                    TrPathNodes ( 4
                {pathNodes}
                    )
                )
                """);
            return pathFile;
        }

        public TestContext TestContext { get; set; }
    }
}
