using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Base;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.AIs;
using Orts.Simulation.Timetables;

namespace Tests.FreeTrainSimulator.Simulator
{
    [TestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class TimetablePathCacheTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        public async Task ReusesPassingGraphAndRebuildsAfterCorruptionOrNativeInputChangesAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(TimetablePathCacheTests), nameof(ReusesPassingGraphAndRebuildsAfterCorruptionOrNativeInputChangesAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, RuntimeInfo.UserDataFolder);
            await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel source = await fixture.GeneratePassingPath(false, token).ConfigureAwait(false);
            source = await PathModelHandler.UpdatePath(source, fixture.Route, token).ConfigureAwait(false);
            string cacheFile = RuntimeInfo.GetCacheFilePath("Path-v2", source.Hierarchy());

            Assert.IsFalse(File.Exists(cacheFile));
            AIPath cold = Load(source.Id);
            byte[] original = await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false);
            File.SetLastWriteTimeUtc(cacheFile, DateTime.UnixEpoch);
            DateTime cachedTime = File.GetLastWriteTimeUtc(cacheFile);
            AIPath warm = Load(source.Id);
            Assert.AreEqual(cachedTime, File.GetLastWriteTimeUtc(cacheFile), "A hit must not rewrite the cache.");
            AssertGraph(cold, warm);

            byte[] damaged = (byte[])original.Clone();
            damaged[^1] ^= 1;
            await File.WriteAllBytesAsync(cacheFile, damaged).ConfigureAwait(false);
            AssertGraph(cold, Load(source.Id));
            Assert.AreSequenceEqual(original, await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false));

            using (FileStream locked = File.Open(cacheFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                AssertGraph(cold, Load(source.Id));
            }

            PathModel renamed = await PathModelHandler.UpdatePath(source with { Name = "Changed path name" }, fixture.Route, token).ConfigureAwait(false);
            AIPath updated = Load(renamed.Id);
            byte[] updatedBytes = await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false);
            Assert.AreEqual(renamed.Name, updated.PathName);
            Assert.IsFalse(original.SequenceEqual(updatedBytes), "Changing native path data must invalidate the cache.");

            TrackDatabase database = fixture.Track.TrackDatabase with
            {
                TrackItemSelectors = ImmutableDictionary<int, TrackItemIndex>.Empty.Add(1, new TrackItemIndex { TrackItems = [] }),
            };
            EvictLoadedModel<TrackModel>(fixture.Route);
            await fixture.CreateSimulator(fixture.Track with { TrackDatabase = database }, false, token).ConfigureAwait(false);
            Assert.IsTrue(RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackItemSelectors.ContainsKey(1));
            AssertGraph(updated, Load(renamed.Id));
            byte[] trackBytes = await File.ReadAllBytesAsync(cacheFile).ConfigureAwait(false);
            Assert.IsFalse(updatedBytes.SequenceEqual(trackBytes), "Changing the native rail database must invalidate the cache.");

            await TrackSectionsModelHandler.Create(fixture.Sections with { TrackSections = fixture.Sections.TrackSections.Add(2, new TrackSection { SectionIndex = 2, Length = 75 }) }, fixture.Route, token).ConfigureAwait(false);
            EvictLoadedModel<TrackSectionModel>(fixture.Route);
            RuntimeDataResolver resolver = RuntimeDataResolver.Instance;
            await RuntimeDataResolver.Initialize(resolver.RouteData, resolver.MetricUnits, resolver.RuntimeReferenceResolver, token).ConfigureAwait(false);
            Assert.IsTrue(RuntimeDataResolver.Instance.TrackSections.TrackSections.ContainsKey(2));
            AssertGraph(updated, Load(renamed.Id));
            byte[] sectionBytes = await File.ReadAllBytesAsync(cacheFile, token).ConfigureAwait(false);
            Assert.IsFalse(trackBytes.SequenceEqual(sectionBytes), "Changing native track sections must invalidate the cache.");
        }

        // Simulate infrastructure reload without changing the route identity or its disk cache key.
        private static void EvictLoadedModel<TModel>(RouteModel route) where TModel : ModelBase
        {
            FieldInfo field = typeof(ContentHandlerBase<TModel>).GetField("modelTaskCache", BindingFlags.Static | BindingFlags.NonPublic);
            ConcurrentDictionary<string, Task<TModel>> cache = (ConcurrentDictionary<string, Task<TModel>>)field.GetValue(null);
            Assert.IsTrue(cache.TryRemove(route.Hierarchy(route.Id), out _));
        }

        private static AIPath Load(string pathId)
        {
            TimetableInfo timetable = new TimetableInfo();
            typeof(TimetableInfo).GetField("binaryPaths", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(timetable, true);
            AIPath result = timetable.LoadPath(pathId, out bool valid);
            Assert.IsTrue(valid);
            Assert.IsNotNull(result);
            return result;
        }

        private static void AssertGraph(AIPath expected, AIPath actual)
        {
            Assert.AreNotSame(expected.FirstNode, actual.FirstNode);
            Assert.AreSame(actual.Nodes[0], actual.FirstNode);
            Assert.IsTrue(actual.Nodes.Any(node => node.NextSidingNode != null));
            Assert.AreSequenceEqual(expected.Nodes.Select(NodeLinks), actual.Nodes.Select(NodeLinks));
            MethodInfo place = typeof(AIPath).GetMethod("CreateInitialTraveller", BindingFlags.Instance | BindingFlags.NonPublic);
            TrackTraveller expectedTraveller = (TrackTraveller)place.Invoke(expected, null);
            TrackTraveller actualTraveller = (TrackTraveller)place.Invoke(actual, null);
            Assert.AreEqual((expectedTraveller.TrackNodeIndex, expectedTraveller.Direction), (actualTraveller.TrackNodeIndex, actualTraveller.Direction));
        }

        private static (int? Main, int? Siding, int MainTrack, int SidingTrack, int Type, int WaitTime, int WaitUntil) NodeLinks(AIPathNode node) =>
            (node.NextMainNode?.Index, node.NextSidingNode?.Index, node.NextMainTVNIndex, node.NextSidingTVNIndex, (int)node.Type, node.WaitTimeS, node.WaitUntil);
    }
}