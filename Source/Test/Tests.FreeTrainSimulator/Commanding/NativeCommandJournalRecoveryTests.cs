using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(2.0, 0.0, 0.0, 0.2f, false)]
        [DataRow(0.0, 0.0, 0.0, 0.2f, false)]
        [DataRow(0.875, 0.0, 0.125, 0.35f, false)]
        [DataRow(0.75, 0.0, 0.25, 0.35f, false)]
        [DataRow(0.625, 0.25, 0.375, 0.75f, false)]
        [DataRow(0.125, 0.25, 0.875, 0.85f, true)]
        [DataRow(0.0, 0.25, 1.0, 0.85f, false)]
        public async Task RetainedCommandJournalRecoveryStopsAtAnExclusiveCutoffAsync(double margin, double restoredOffset, double cutoffOffset, float expectedBrake, bool tornTail)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRecoveryStopsAtAnExclusiveCutoffAsync),
                [margin, restoredOffset, cutoffOffset, expectedBrake, tornTail], TestContext, true).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-retained-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) next = RetainedPair(directory, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                double start = live.ClockTime;
                bool entirelySameClock = margin == 0 && cutoffOffset == 0;
                live.PlayerLocomotive.SetTrainBrakeValue(0.2f);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                if (!entirelySameClock)
                    live.Update(0.25);
                live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.65f);
                live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                if (!entirelySameClock)
                    live.Update(0.5);
                live.PlayerLocomotive.SetTrainBrakeValue(0.85f);
                if (!entirelySameClock)
                    live.Update(0.25);
                if (margin == 0)
                    live.PlayerLocomotive.SetTrainBrakeValue(0.95f);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                if (tornTail)
                {
                    using (FileStream stream = File.Open(next.JournalPath, FileMode.Append))
                    {
                        stream.WriteByte(1);
                    }
                }

                (Simulation recovered, bool incomplete) = await CommandLog.RecoverCommandJournalAsync([root, next], margin, (selections, cancellationToken) => InitializeRetainedRecoveryAsync(live, selections, cancellationToken), token).ConfigureAwait(false);
                Assert.AreEqual(tornTail, incomplete);
                Assert.AreEqual(start + restoredOffset, recovered.ClockTime);
                Assert.AreEqual(cutoffOffset == 0, recovered.Log.ReplayCutoff);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(5).Status);
                Assert.IsTrue(recovered.Log.ReplayOwnsInput);
                Assert.AreEqual(start + cutoffOffset, recovered.ClockTime);
                Assert.AreEqual(expectedBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                double pausedGameTime = recovered.GameTime;
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(5).Status);
                Assert.AreEqual(pausedGameTime, recovered.GameTime);
                Assert.AreEqual(expectedBrake, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        public async Task RetainedCommandJournalRecoveryRejectsInvalidChainBeforeInitializationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RetainedCommandJournalRecoveryRejectsInvalidChainBeforeInitializationAsync),
                [], TestContext, true).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-retained-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) middle = RetainedPair(directory, "middle");
            (string JournalPath, string BaselinePath) tip = RetainedPair(directory, "tip");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.3f);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, middle.JournalPath, middle.BaselinePath, token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertInvalidAsync([middle, tip]).ConfigureAwait(false);
                await AssertInvalidAsync([root, tip]).ConfigureAwait(false);
                await AssertInvalidAsync([root, (middle.JournalPath, tip.BaselinePath), tip]).ConfigureAwait(false);

                byte[] original = await File.ReadAllBytesAsync(root.JournalPath, token).ConfigureAwait(false);
                using (FileStream stream = File.Open(root.JournalPath, FileMode.Append))
                {
                    stream.WriteByte(1);
                }
                await AssertInvalidAsync([root, middle, tip]).ConfigureAwait(false);

                // Keep the root header and clock valid, but remove the committed batch referenced by the middle segment.
                int headerLength = BinaryPrimitives.ReadInt32LittleEndian(original);
                const int frameOverhead = 2 * sizeof(int) + System.Security.Cryptography.SHA256.HashSizeInBytes;
                using (FileStream stream = File.Open(root.JournalPath, FileMode.Open, FileAccess.Write))
                {
                    stream.SetLength(headerLength + frameOverhead);
                }
                await AssertInvalidAsync([root, middle]).ConfigureAwait(false);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }

            Task AssertInvalidAsync((string JournalPath, string BaselinePath)[] pairs) => Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                CommandLog.RecoverCommandJournalAsync(pairs, 0, (_, _) => throw new AssertFailedException("Invalid chains must not initialize a simulator."), token));
        }

        private static (string JournalPath, string BaselinePath) RetainedPair(string directory, string name) =>
            (Path.Combine(directory, name + ".journal"), Path.Combine(directory, name + ".baseline"));

        private static async Task<Simulation> InitializeRetainedRecoveryAsync(Simulation live, ProfileSelectionsModel selections, CancellationToken cancellationToken)
        {
            Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
            fresh.SetExplore(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(selections.WagonSetId), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
            fresh.GamePaused = false;
            return fresh;
        }
    }
}