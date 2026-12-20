using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Processes;

namespace Tests.FreeTrainSimulator.Simulator
{
    [TestClass]
    public sealed class LoadingProgressCacheFileTests
    {
        public TestContext TestContext { get; set; }

        [TestMethod]
        public async Task PreservesLegacyBytesAndIgnoresMissingCorruptOrMismatchedEntriesAsync()
        {
            const string key = "ACTIVITY";
            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-load-cache-");
            try
            {
                string file = Path.Combine(directory.FullName, "progress.dat");
                Assert.IsNull(await LoadingProgressCacheFile.ReadAsync(file, key, 3, token).ConfigureAwait(false));
                byte[] legacy = MemoryPackSerializer.Serialize(new LegacyLoadingProgress
                {
                    DataKey = key,
                    LoadingDuration = TimeSpan.FromSeconds(20),
                    Samples = [12, 40, 100],
                });
                await File.WriteAllBytesAsync(file, legacy, token).ConfigureAwait(false);
                LoadingProgressCacheEntry entry = await LoadingProgressCacheFile.ReadAsync(file, key, 3, token).ConfigureAwait(false);
                Assert.IsNotNull(entry);
                Assert.AreEqual(TimeSpan.FromSeconds(20), entry.LoadingDuration);
                await LoadingProgressCacheFile.WriteAsync(file, entry, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(legacy, await File.ReadAllBytesAsync(file, token).ConfigureAwait(false));
                using (FileStream locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.IsNull(await LoadingProgressCacheFile.ReadAsync(file, key, 3, token).ConfigureAwait(false));
                    await LoadingProgressCacheFile.WriteAsync(file, entry with { DataKey = "OTHER" }, token).ConfigureAwait(false);
                }
                Assert.AreSequenceEqual(legacy, await File.ReadAllBytesAsync(file, token).ConfigureAwait(false));
                Assert.IsNull(await LoadingProgressCacheFile.ReadAsync(file, "OTHER", 3, token).ConfigureAwait(false));
                Assert.IsNull(await LoadingProgressCacheFile.ReadAsync(file, key, 4, token).ConfigureAwait(false));
                await File.WriteAllBytesAsync(file, [1, 2, 3], token).ConfigureAwait(false);
                Assert.IsNull(await LoadingProgressCacheFile.ReadAsync(file, key, 3, token).ConfigureAwait(false));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }

    [MemoryPackable]
    internal sealed partial class LegacyLoadingProgress
    {
        public string DataKey { get; init; }
        public TimeSpan LoadingDuration { get; init; }
        public Collection<long> Samples { get; init; }
    }
}