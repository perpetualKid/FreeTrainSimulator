using System;
using System.Collections.Immutable;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Toolbox.PathEditing;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class ContentHeaderBrowsingTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        public async Task PathsBrowseWithTruncatedPayloadAndReopenAfterEditorSave()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel route = CreateRoute(CreateFolder());
            PathModel path = new PathModel { Id = "path", Name = "Original", Start = "A", End = "B", PlayerPath = true };
            await WriteHeaderPrefix<PathModelHeader>(MemoryPackSerializer.Serialize(path), path.Id, route, token).ConfigureAwait(false);

            await Assert.ThrowsExactlyAsync<MemoryPackSerializationException>(() => route.PathModel(path.Id, token).AsTask()).ConfigureAwait(false);
            PathModelHeader header = (await route.GetPaths(token).ConfigureAwait(false))[0];
            Assert.AreEqual((path.Id, "A", "B", true), (header.Id, header.Start, header.End, header.PlayerPath));
            Assert.AreSame(route, header.Parent);
            Assert.AreSame(header, await PathModelHandler.GetCore(path.Id, route, token).ConfigureAwait(false));
            await Assert.ThrowsExactlyAsync<MemoryPackSerializationException>(() => header.GetExtended(token).AsTask()).ConfigureAwait(false);
            Assert.AreEqual(1, await PathEditor.ValidateRoutePaths(route, null, false, token).ConfigureAwait(false));
            await Assert.ThrowsExactlyAsync<MemoryPackSerializationException>(() => route.PathModelUncached(path.Id, token)).ConfigureAwait(false);

            await route.Save(path with { Name = "Edited" }, token).ConfigureAwait(false);
            PathModelHeader edited = (await route.GetPaths(token).ConfigureAwait(false))[0];
            Assert.AreEqual("Edited", edited.Name);
            PathModel opened = await edited.GetExtended(token).ConfigureAwait(false);
            Assert.AreEqual("Edited", opened.Name);
            Assert.AreSame(opened, await route.PathModel(path.Id, token).ConfigureAwait(false));
            PathModel uncached = await route.PathModelUncached(path.Id, token).ConfigureAwait(false);
            Assert.AreNotSame(opened, uncached);
            Assert.AreEqual("Edited", uncached.Name);
        }

        [TestMethod]
        public async Task RoutesBrowseWithTruncatedPayload()
        {
            CancellationToken token = TestContext.CancellationToken;
            FolderModel folder = CreateFolder();
            RouteModel route = CreateRoute(folder) with { Description = "Route description", MetricUnits = true, RouteKey = "Extended" };
            await WriteHeaderPrefix<RouteModelHeader>(MemoryPackSerializer.Serialize(route), route.Id, folder, token).ConfigureAwait(false);

            RouteModelHeader header = (await folder.GetRoutes(token).ConfigureAwait(false))[0];
            Assert.AreEqual((route.Id, route.Description, true), (header.Id, header.Description, header.MetricUnits));
            Assert.AreSame(folder, header.Parent);
            await Assert.ThrowsExactlyAsync<MemoryPackSerializationException>(() => header.GetExtended(token).AsTask()).ConfigureAwait(false);
            Assert.AreSame(header, await RouteModelHandler.GetCore(route.Id, folder, token).ConfigureAwait(false));
        }

        [TestMethod]
        public async Task ActivitiesBrowseWithTruncatedPayloadAndKeepExploreEntries()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel route = CreateRoute(CreateFolder());
            ActivityModel activity = new ActivityModel { Id = "activity", Briefing = "Briefing", PathId = "path", InitialSpeed = 5 };
            await WriteHeaderPrefix<ActivityModelHeader>(MemoryPackSerializer.Serialize(activity), activity.Id, route, token).ConfigureAwait(false);

            ImmutableArray<ActivityModelHeader> activities = await route.GetActivities(token).ConfigureAwait(false);
            Assert.HasCount(3, activities);
            ActivityModelHeader header = activities[0];
            Assert.AreEqual((activity.Id, activity.Briefing, activity.PathId), (header.Id, header.Briefing, header.PathId));
            Assert.AreSame(route, header.Parent);
            Assert.AreSame(CommonModelInstances.ExploreMode, activities[1]);
            Assert.AreSame(CommonModelInstances.ExploreActivityMode, activities[2]);
            await Assert.ThrowsExactlyAsync<MemoryPackSerializationException>(() => header.GetExtended(token).AsTask()).ConfigureAwait(false);
            Assert.AreSame(header, await ActivityModelHandler.GetCore(activity.Id, route, token).ConfigureAwait(false));
        }

        [TestMethod]
        public async Task ActivityBriefingLargerThanFastBrowseLimitRemainsReadable()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel route = CreateRoute(CreateFolder());
            ActivityModel activity = new ActivityModel { Id = "large", Briefing = new string('a', 70 * 1024), InitialSpeed = 5 };
            await route.SaveImportedAsync(activity, token).ConfigureAwait(false);

            ActivityModelHeader header = (await route.GetActivities(token).ConfigureAwait(false))[0];
            Assert.AreEqual(activity.Briefing, header.Briefing);
            Assert.AreEqual(activity.InitialSpeed, (await header.GetExtended(token).ConfigureAwait(false)).InitialSpeed);
        }

        [TestMethod]
        public async Task StandalonePathHeaderRemainsBrowsable()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel route = CreateRoute(CreateFolder());
            PathModelHeader path = new PathModelHeader { Id = "standalone", Start = "A", End = "B" };
            await WriteFile<PathModelHeader>(MemoryPackSerializer.Serialize(path), path.Id, route, token).ConfigureAwait(false);

            ImmutableArray<PathModelHeader> paths = await route.GetPaths(token).ConfigureAwait(false);
            Assert.HasCount(1, paths);
            Assert.AreEqual((path.Id, path.Start, path.End), (paths[0].Id, paths[0].Start, paths[0].End));
            Assert.AreSame(route, paths[0].Parent);
        }

        [TestMethod]
        public async Task OpeningNewActivityRefreshesPreviouslyCachedList()
        {
            CancellationToken token = TestContext.CancellationToken;
            RouteModel route = CreateRoute(CreateFolder());
            Assert.HasCount(2, await route.GetActivities(token).ConfigureAwait(false));

            ActivityModel activity = new ActivityModel { Id = "published", InitialSpeed = 5 };
            await route.SaveImportedAsync(activity, token).ConfigureAwait(false);
            ActivityModel opened = await route.ActivityModel(activity.Id, token).ConfigureAwait(false);
            ImmutableArray<ActivityModelHeader> activities = await route.GetActivities(token).ConfigureAwait(false);
            Assert.HasCount(3, activities);
            Assert.AreSame(opened, activities[0]);
            Assert.AreEqual(activity.InitialSpeed, opened.InitialSpeed);
        }

        [TestMethod]
        public async Task TestActivityDiscoveryReflectsRefreshedBrowseListAndExcludesExploreModes()
        {
            CancellationToken token = TestContext.CancellationToken;
            FolderModel folder = CreateFolder();
            ContentModel content = new ContentModel([folder]);
            content.Initialize(null);
            RouteModel route = CreateRoute(folder) with { Name = "Test route" };
            await folder.SaveImportedAsync(route, token).ConfigureAwait(false);
            Assert.IsEmpty(await content.LoadTestActivities(token).ConfigureAwait(false));

            ActivityModel activity = new ActivityModel { Id = "authored", Name = "Authored activity", ActivityType = ActivityType.Activity };
            await route.SaveImportedAsync(activity, token).ConfigureAwait(false);
            // Opening a newly published activity marks the existing browse list for refresh.
            Assert.IsNotNull(await route.ActivityModel(activity.Id, token).ConfigureAwait(false));

            ImmutableArray<TestActivityModel> activities = await content.LoadTestActivities(token).ConfigureAwait(false);
            Assert.HasCount(1, activities);
            Assert.AreEqual((activity.Id, activity.Name, route.Name, folder.Name, ActivityType.Activity),
                (activities[0].Id, activities[0].Activity, activities[0].Route, activities[0].Folder, activities[0].ActivityType));
        }

        [TestMethod]
        public async Task CanceledTestActivityDiscoveryCanBeRetriedWithWarmBrowseLists()
        {
            CancellationToken token = TestContext.CancellationToken;
            FolderModel folder = CreateFolder();
            ContentModel content = new ContentModel([folder]);
            content.Initialize(null);
            RouteModel route = CreateRoute(folder);
            await folder.SaveImportedAsync(route, token).ConfigureAwait(false);
            ActivityModel activity = new ActivityModel { Id = "authored", ActivityType = ActivityType.Activity };
            await route.SaveImportedAsync(activity, token).ConfigureAwait(false);
            Assert.HasCount(1, await content.LoadTestActivities(token).ConfigureAwait(false));

            await Assert.ThrowsAsync<OperationCanceledException>(() => content.LoadTestActivities(new CancellationToken(true))).ConfigureAwait(false);

            ImmutableArray<TestActivityModel> activities = await content.LoadTestActivities(token).ConfigureAwait(false);
            Assert.HasCount(1, activities);
            Assert.AreEqual(activity.Id, activities[0].Id);
        }

        [TestMethod]
        public async Task TestActivityDiscoveryReturnsEveryFolderInConfiguredOrder()
        {
            CancellationToken token = TestContext.CancellationToken;
            ContentModel content = new ContentModel([CreateFolder(), CreateFolder(), CreateFolder()]);
            content.Initialize(null);
            foreach (FolderModel folder in content.ContentFolders)
            {
                RouteModel route = CreateRoute(folder);
                await folder.SaveImportedAsync(route, token).ConfigureAwait(false);
                await route.SaveImportedAsync(new ActivityModel { Id = "authored", Name = folder.Name, ActivityType = ActivityType.Activity }, token).ConfigureAwait(false);
            }

            for (int pass = 0; pass < 2; pass++)
            {
                ImmutableArray<TestActivityModel> activities = await content.LoadTestActivities(token).ConfigureAwait(false);
                Assert.HasCount(content.ContentFolders.Length, activities);
                for (int index = 0; index < activities.Length; index++)
                {
                    string folderName = content.ContentFolders[index].Name;
                    Assert.AreEqual((folderName, folderName, ActivityType.Activity),
                        (activities[index].Folder, activities[index].Activity, activities[index].ActivityType));
                }
            }
        }

        private static FolderModel CreateFolder() => new FolderModel(Guid.NewGuid().ToString("N"), string.Empty, new ContentModel());

        private static RouteModel CreateRoute(FolderModel folder)
        {
            RouteModel route = new RouteModel(WorldLocation.None) { Id = "route" };
            route.Initialize(folder);
            return route;
        }

        private static async Task WriteHeaderPrefix<THeader>(byte[] bytes, string id, ModelBase parent, CancellationToken token)
            where THeader : ModelBase, IMemoryPackable<THeader>, new()
        {
            using (MemoryStream stream = new MemoryStream(bytes))
            {
                _ = await HeaderModelHandler<THeader>.ReadAsync(stream, bytes.Length, token).ConfigureAwait(false);
                Assert.IsLessThan(stream.Length, stream.Position);
                await WriteFile<THeader>(bytes.AsMemory(0, (int)stream.Position), id, parent, token).ConfigureAwait(false);
            }
        }

        private static Task WriteFile<THeader>(ReadOnlyMemory<byte> bytes, string id, ModelBase parent, CancellationToken token) where THeader : ModelBase
        {
            string destination = ModelFileResolver<THeader>.FilePath(id, parent) + ContentHandlerBase<THeader>.SaveStateExtension;
            _ = Directory.CreateDirectory(Path.GetDirectoryName(destination));
            return File.WriteAllBytesAsync(destination, bytes, token);
        }
    }
}
