using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Imported.State;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class JournalRecoverySnapshotFileTests
    {
        [TestMethod]
        public async Task RecoveryFileRoundTripsDetachedSnapshotAndRejectsPreviousVersionAsync()
        {
            string path = JournalRecoverySnapshotFile.ResolvePath($"journal-{Guid.NewGuid():N}.recovery");
            try
            {
                TrainBrakeMotionState motion = new TrainBrakeMotionState(0.25f, 0.3f, 1, 1, null, false);
                Guid interaction = Guid.NewGuid();
                TrainBrakeCaptureState brake = new TrainBrakeCaptureState(
                    new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(interaction, 100, 100, ContinuousInteractionPhase.Started, false, ContinuousInteractionEndReason.None), motion),
                    new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(interaction, 100, 101, ContinuousInteractionPhase.Progress, false, ContinuousInteractionEndReason.None), motion), null);
                JournalCheckpoint checkpoint = new JournalCheckpoint(Guid.NewGuid(), Guid.NewGuid(), 2, 101, brake);
                SimulatorSaveState snapshot = new SimulatorSaveState { ClockTime = 101, WeatherFile = "original-weather" };
                byte[] frozen = JournalRecoverySnapshotFile.Freeze(new JournalRecoverySnapshot(checkpoint, "route", "path", default(WorldLocation), snapshot));
                snapshot.WeatherFile = "later-weather";
                await JournalRecoverySnapshotFile.PublishAsync(path, frozen, CancellationToken.None).ConfigureAwait(false);

                JournalRecoverySnapshot recovered = await JournalRecoverySnapshotFile.ReadAsync(path, CancellationToken.None).ConfigureAwait(false);
                Assert.AreEqual(checkpoint.SessionId, recovered.Checkpoint.SessionId);
                Assert.AreEqual(checkpoint.BaselineId, recovered.Checkpoint.BaselineId);
                Assert.AreEqual(2L, recovered.Checkpoint.BatchNumber);
                Assert.AreEqual(101d, recovered.Snapshot.ClockTime);
                Assert.AreEqual("original-weather", recovered.Snapshot.WeatherFile);
                Assert.IsTrue(recovered.Checkpoint.MatchesBrake(brake));
                Assert.IsFalse(recovered.Checkpoint.MatchesBrake(null));

                byte[] bytes = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                bytes[7] = (byte)'1';
                await File.WriteAllBytesAsync(path, bytes, TestContext.CancellationToken).ConfigureAwait(false);
                InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => JournalRecoverySnapshotFile.ReadAsync(path, CancellationToken.None)).ConfigureAwait(false);
                Assert.Contains("version", failure.Message);
            }
            finally
            {
                File.Delete(path);
            }
        }

        public TestContext TestContext { get; set; }
    }
}