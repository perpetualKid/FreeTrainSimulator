using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.ActivityRunner
{
    [TestClass]
    public class RecoveryProfileSettingsTests
    {
        [TestMethod]
        public void RecoveryRecordingDefaultsOnAndPreservesOptOut()
        {
            ProfileUserSettingsModel settings = new ProfileUserSettingsModel();
            Assert.IsTrue(settings.RecoveryRecording);

            settings.RecoveryRecording = false;
            ProfileUserSettingsModel restored = MemoryPackSerializer.Deserialize<ProfileUserSettingsModel>(MemoryPackSerializer.Serialize(settings));
            Assert.IsFalse(restored.RecoveryRecording);
        }
    }
}