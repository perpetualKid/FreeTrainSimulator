using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Models.Handler
{
    [TestClass]
    public sealed class ProfileSettingModelHandlerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task UnpublishedSettingsLeavePreviousBytesAndReloadIntoExistingInstance(bool cancel)
        {
            string name = $"profile-settings-{Guid.NewGuid():N}";
            ProfileModel profile = new ProfileModel(name);
            ProfileSelectionsModel settings = new ProfileSelectionsModel { Id = name, Name = name, RouteId = "original" };
            settings.Initialize(profile);
            string path = ModelFileResolver<ProfileSelectionsModel>.FilePath(settings) + ProfileSettingModelHandler<ProfileSelectionsModel>.SaveStateExtension;

            await ProfileSettingModelHandler<ProfileSelectionsModel>.ToFile(settings, CancellationToken.None).ConfigureAwait(false);
            byte[] original = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            ProfileSelectionsModel published = null;
            int consumed = MemoryPackSerializer.Deserialize(original, ref published);
            Assert.AreEqual(original.Length, consumed);
            SnapshotAssert.AreEquivalent(settings, published);

            settings.RouteId = "replacement";
            if (cancel)
            {
                await Assert.ThrowsAsync<OperationCanceledException>(() =>
                    ProfileSettingModelHandler<ProfileSelectionsModel>.ToFile(settings, new CancellationToken(true))).ConfigureAwait(false);
            }
            else
            {
                using (FileStream locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Assert.ThrowsAsync<IOException>(() =>
                        ProfileSettingModelHandler<ProfileSelectionsModel>.ToFile(settings, CancellationToken.None)).ConfigureAwait(false);
                }
            }

            Assert.AreSequenceEqual(original, await File.ReadAllBytesAsync(path).ConfigureAwait(false));
            Assert.IsEmpty(Directory.GetFiles(Path.GetDirectoryName(path), "*.tmp"));

            ProfileSelectionsModel loaded = await ProfileSettingModelHandler<ProfileSelectionsModel>.FromFile(settings, CancellationToken.None).ConfigureAwait(false);
            Assert.AreSame(settings, loaded);
            Assert.AreEqual("original", loaded.RouteId);
        }
    }
}