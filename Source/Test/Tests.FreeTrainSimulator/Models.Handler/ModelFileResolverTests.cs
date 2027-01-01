using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models.Handler
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class ModelFileResolverTests
    {
        private sealed record UnannotatedModel : ModelBase
        {
            public override ModelBase Parent => _parent;
        }

        [TestMethod]
        public async Task ContentModelTest()
        {
            ContentModel model = await ContentModel.None.Get(CancellationToken.None).ConfigureAwait(false);
            Assert.IsNotNull(model);
        }

#if !UPGRADECONTENT
        [TestMethod]
        [DataRow("2.1.2", true)]
        [DataRow("2.1.3-dev.2", true)]
        [DataRow("2.1.3-dev.6", true)]
        [DataRow("2.1.3-dev.7", false)]
        [DataRow("2.1.3-dev.8", false)]
        public void ContentRefreshUsesRouteStorageVersionBoundary(string version, bool expectedRefresh)
        {
            ContentModel model = new ContentModel { Version = version };

            Assert.AreEqual(expectedRefresh, model.RefreshRequired());
        }
#endif

        [TestMethod]
        public void ContentModelFolderPathTest()
        {
            ContentModel model = new ContentModel();
            string genericTargetFileName = ModelFileResolver<ContentModel>.FolderPath(model);
            Assert.IsTrue(genericTargetFileName.EndsWith("\\Content", System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void CurrentProfileFilePathTest()
        {
            AllProfileSettingsModel current = new AllProfileSettingsModel
            {
                Profile = "Something"
            };
            string targetFileName = ModelFileResolver<AllProfileSettingsModel>.FilePath(current);
            Assert.IsTrue(targetFileName.EndsWith($"{ModelFileResolver<AllProfileSettingsModel>.SubFolder}\\{ModelFileResolver<AllProfileSettingsModel>.FileExtension}", System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void ProfileExtensionTest()
        {
            string profileModelExtension = ModelFileResolver<ProfileModel>.FileExtension;
            Assert.AreEqual(".profile", profileModelExtension);
        }

        [TestMethod]
        public void ProfileSubFolderTest()
        {
            string profileFolder = ModelFileResolver<ProfileModel>.SubFolder;
            Assert.AreEqual("Profiles", profileFolder);
        }

        [TestMethod]
        public void ProfileFilePathTest()
        {
            string targetFileName = ModelFileResolver<ProfileModel>.FilePath<ProfileModel>("Default", null);
            Assert.IsTrue(targetFileName.EndsWith("Profiles\\Default.profile", System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public async Task ProfileSelectionsExtensionTest()
        {
            ProfileModel profile = new ProfileModel("TestDefault");
            ProfileSelectionsModel profileSelections = new ProfileSelectionsModel() { Id = "TestDefault" };
            profileSelections.Initialize(profile);
            Assert.AreEqual(profileSelections, await ProfileSettingModelHandler<ProfileSelectionsModel>.FromFile(profileSelections, CancellationToken.None).ConfigureAwait(false));
            string targetFileName = ModelFileResolver<ProfileSelectionsModel>.FilePath(profileSelections);
            Assert.IsTrue(targetFileName.EndsWith("Profiles\\TestDefault\\TestDefault.selections", System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void MultipleExtensionTest()
        {
            string profileModelExtension = ModelFileResolver<ProfileModel>.FileExtension;
            string pathModelExtension = ModelFileResolver<PathModelHeader>.FileExtension;
            Assert.AreEqual(".profile", profileModelExtension);
            Assert.AreEqual(".path", pathModelExtension);
        }

        [TestMethod]
        public void PathExtensionTest()
        {
            string pathModelExtension = ModelFileResolver<PathModelHeader>.FileExtension;
            Assert.AreEqual(".path", pathModelExtension);
        }

        [TestMethod]
        public void PathSubFolderTest()
        {
            string profileModelExtension = ModelFileResolver<PathModelHeader>.SubFolder;
            Assert.AreEqual("TrainPaths", profileModelExtension);
        }

        [TestMethod]
        public void PathStorageNamesDoNotDependOnExistingFileCasing()
        {
            RouteModel route = new RouteModel(WorldLocation.None) { Id = $"Resolver-{System.Guid.NewGuid():N}" };
            PathModel path = new PathModel { Id = "Hill.loop" };
            path.Initialize(route);

            string folder = ModelFileResolver<PathModelHeader>.FolderPath(route);
            string nativePath = Path.Combine(folder, "Hill.loop.path.save");
            string importedPath = Path.Combine(folder, "Hill.loop.path.import");
            Assert.AreEqual(nativePath, ModelFileResolver<PathModelHeader>.NativePath(path.Id, route));
            Assert.AreEqual(importedPath, ModelFileResolver<PathModelHeader>.ImportedPath(path.Id, route));

            _ = Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "HILL.LOOP.PATH.SAVE"), []);
            File.WriteAllBytes(Path.Combine(folder, "HILL.LOOP.PATH.IMPORT"), []);

            Assert.AreEqual(nativePath, ModelFileResolver<PathModelHeader>.NativePath(path.Id, route));
            Assert.AreEqual(importedPath, ModelFileResolver<PathModelHeader>.ImportedPath(path.Id, route));
        }

        [TestMethod]
        [DataRow(false, " ")]
        [DataRow(true, " ")]
        [DataRow(false, "subfolder/path")]
        [DataRow(true, "subfolder\\path")]
        public async Task PathStorageNamesAreConstructedButWritesRejectInvalidIds(bool imported, string id)
        {
            RouteModel route = new RouteModel(WorldLocation.None) { Id = $"Resolver-{System.Guid.NewGuid():N}" };
            PathModel path = new PathModel { Id = id, Imported = imported };

            string folder = ModelFileResolver<PathModelHeader>.FolderPath(route);
            string name = imported ? ModelFileResolver<PathModelHeader>.ImportedPath(id, route) : ModelFileResolver<PathModelHeader>.NativePath(id, route);
            Assert.AreEqual(Path.GetFullPath(Path.Combine(folder, id + (imported ? ".path.import" : ".path.save"))), name);

            _ = await Assert.ThrowsExactlyAsync<System.ArgumentException>(() => imported
                ? ContentHandlerBase<PathModelHeader>.Create(path, route, CancellationToken.None)
                : route.Save(path, CancellationToken.None)).ConfigureAwait(false);
            Assert.IsFalse(Directory.Exists(folder));
        }

        [TestMethod]
        public void RouteFilePathTest()
        {
            ContentModel content = new ContentModel();
            FolderModel folder = new FolderModel("RouteTestFolder", "C:\\", content);
            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = "RouteFilePathTest",
            };
            routeModel.Initialize(folder);
            string targetFileName = ModelFileResolver<RouteModelHeader>.FilePath(routeModel);
            Assert.IsTrue(targetFileName.EndsWith($"Content\\{folder.Name}\\{routeModel.Id}.route", System.StringComparison.OrdinalIgnoreCase));
            Assert.AreEqual(targetFileName + ".save", ModelFileResolver<RouteModelHeader>.NativePath(routeModel.Id, folder));
        }

        [TestMethod]
        public void PathFilePathTest()
        {
            ContentModel content = new ContentModel(ImmutableArray<FolderModel>.Empty);
            FolderModel folder = new FolderModel("RouteTestFolder", "C:\\", content);
            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = "RouteFilePathTest",
            };
            routeModel.Initialize(folder);
            PathModelHeader pathModel = new PathModelHeader()
            {
                Id = "PathFilePathTest",
            };
            pathModel.Initialize(routeModel);
            string targetFileName = ModelFileResolver<PathModelHeader>.FilePath(pathModel);
            Assert.IsTrue(targetFileName.EndsWith(Path.Combine("Content", content.Name, folder.Name, routeModel.Id, "TrainPaths", pathModel.Id + ModelFileResolver<PathModelHeader>.FileExtension), System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void PathFileFromNamePathTest()
        {
            ContentModel content = new ContentModel(ImmutableArray<FolderModel>.Empty);
            FolderModel folder = new FolderModel("RouteTestFolder", "C:\\", content);
            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = "RouteFilePathTest",
            };
            routeModel.Initialize(folder);
            string pathId = "PathFilePathTest";
            string targetFileName = ModelFileResolver<PathModelHeader>.FilePath<RouteModelHeader>(pathId, routeModel);
            Assert.IsTrue(targetFileName.EndsWith(Path.Combine("Content", content.Name, folder.Name, routeModel.Id, "TrainPaths", pathId + ModelFileResolver<PathModelHeader>.FileExtension), System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void PathFolderPathTest()
        {
            ContentModel content = new ContentModel(ImmutableArray<FolderModel>.Empty);
            FolderModel folder = new FolderModel("TestFolder", "C:\\", content);
            RouteModel routeModel = new RouteModel(WorldLocation.None)
            {
                Id = "TestRoute",
            };
            routeModel.Initialize(folder);
            string targetRouteFolderName = ModelFileResolver<RouteModelHeader>.FolderPath(routeModel);
            string targetPathFolderName = ModelFileResolver<PathModelHeader>.FolderPath(routeModel);
            Assert.AreEqual("..", Path.GetRelativePath(targetPathFolderName, targetRouteFolderName));
            Assert.IsTrue(targetPathFolderName.EndsWith(Path.Combine("Content", content.Name, folder.Name, routeModel.Id, "TrainPaths"), System.StringComparison.OrdinalIgnoreCase));
        }

        [TestMethod]
        public void ParallelPathResolutionPreservesUnannotatedModelFallbacks()
        {
            UnannotatedModel root = new UnannotatedModel { Id = "UnannotatedRoot" };
            string expectedRootFile = Path.Combine(ModelStore.ContentRoot, root.Id + ".UnannotatedModel.invalid");
            string expectedChildFile = Path.Combine(ModelStore.ContentRoot, root.Id, "TrainPaths", "Child.path");

            _ = Parallel.For(0, 32, index =>
            {
                if (index % 2 == 0)
                    Assert.AreEqual(expectedChildFile, ModelFileResolver<PathModelHeader>.FilePath("Child", root));
                else
                    Assert.AreEqual(expectedRootFile, ModelFileResolver<UnannotatedModel>.FilePath(root));
            });
        }

    }
}
