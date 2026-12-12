using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task CommandJournalHandoffSeparatesEqualClockInputsAndRetainsEarlierBoundaryAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CommandJournalHandoffSeparatesEqualClockInputsAndRetainsEarlierBoundaryAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-handoff-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            string previousPath = Path.Combine(directory, "previous.journal");
            string nextPath = Path.Combine(directory, "next.journal");
            string previousBaseline = Path.ChangeExtension(previousPath, ".baseline");
            string nextBaseline = Path.ChangeExtension(nextPath, ".baseline");
            Guid sessionId = Guid.NewGuid();
            Guid baselineId = Guid.NewGuid();
            CommandJournalRecording previous = null;
            CommandJournalRecording next = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                previous = await live.Log.StartRecoverableCommandJournalRecordingAsync(previousPath, previousBaseline,
                    sessionId, baselineId, StartupSelections(live), token).ConfigureAwait(false);
                // Reaching the batch threshold creates an earlier durable boundary before the forced drain.
                for (int index = 0; index < 256; index++)
                    live.PlayerLocomotive.SetTrainBrakeValue(index % 2 == 0 ? 0.2f : 0.3f);
                live.Update(0.125);
                double earlierClock = live.ClockTime;
                live.Update(0.125);
                live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                double handoffClock = live.ClockTime;
                next = await live.Log.HandoffCommandJournalRecordingAsync(previous, nextPath, nextBaseline, token).ConfigureAwait(false);
                Assert.IsFalse(previous.RecordingActive);
                Assert.IsTrue((await previous.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                Assert.IsTrue(next.RecordingActive);
                byte[] oldJournal = await File.ReadAllBytesAsync(previousPath, token).ConfigureAwait(false);
                byte[] oldBaseline = await File.ReadAllBytesAsync(previousBaseline, token).ConfigureAwait(false);

                // This is a later input despite having the same clock as the old segment's final input.
                live.PlayerLocomotive.SetTrainBrakeValue(0.75f);
                Assert.AreEqual(handoffClock, live.ClockTime);
                Assert.IsTrue((await next.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                Assert.AreSequenceEqual(oldJournal, await File.ReadAllBytesAsync(previousPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(oldBaseline, await File.ReadAllBytesAsync(previousBaseline, token).ConfigureAwait(false));

                using (FileStream unavailablePredecessor = File.Open(previousPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Simulation successor = await RecoverHandoffPairAsync(live, nextPath, nextBaseline, token).ConfigureAwait(false);
                    Assert.AreEqual(handoffClock, successor.ClockTime);
                    Assert.AreEqual(0.55f, successor.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                    Assert.IsTrue(PlayHandoffBatch(successor));
                    Assert.AreEqual(handoffClock, successor.ClockTime);
                    Assert.AreEqual(0.75f, successor.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                    Assert.IsFalse(PlayHandoffBatch(successor));
                }

                Simulation retained = await RecoverHandoffPairAsync(live, previousPath, previousBaseline, token).ConfigureAwait(false);
                Assert.IsTrue(PlayHandoffBatch(retained));
                Assert.AreEqual(earlierClock, retained.ClockTime);
                Assert.AreEqual(0.3f, retained.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsTrue(PlayHandoffBatch(retained));
                Assert.AreEqual(handoffClock, retained.ClockTime);
                Assert.AreEqual(0.55f, retained.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsFalse(PlayHandoffBatch(retained));

                Simulation earlier = await RecoverHandoffPairAsync(live, previousPath, previousBaseline, token).ConfigureAwait(false);
                Assert.IsTrue(PlayHandoffBatch(earlier));
                Assert.AreEqual(earlierClock, earlier.ClockTime);
                earlier.Log.TakeOverReplay();
                earlier.Update(0.25);
                Assert.AreEqual(0.3f, earlier.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);

                Type journalFile = typeof(CommandJournalRecording).Assembly.GetType("Orts.Simulation.Commanding.Journaling.ReplayJournalFile", true);
                Task scan = (Task)journalFile.GetMethod("ScanAsync", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, [nextPath, (Action<object>)(_ => { }), token]);
                await scan.ConfigureAwait(false);
                object result = scan.GetType().GetProperty("Result").GetValue(scan);
                object header = result.GetType().GetProperty("Header").GetValue(result);
                object predecessor = header.GetType().GetProperty("Predecessor").GetValue(header);
                Assert.AreEqual(sessionId, (Guid)header.GetType().GetProperty("SessionId").GetValue(header));
                Assert.AreNotEqual(baselineId, (Guid)header.GetType().GetProperty("BaselineId").GetValue(header));
                Assert.AreEqual(baselineId, (Guid)predecessor.GetType().GetProperty("BaselineId").GetValue(predecessor));
                Assert.AreEqual(2L, (long)predecessor.GetType().GetProperty("BatchNumber").GetValue(predecessor));
                Assert.AreEqual(257L, (long)predecessor.GetType().GetProperty("InputSequence").GetValue(predecessor));
            }
            finally
            {
                if (next != null)
                    await next.StopAsync().ConfigureAwait(false);
                if (previous != null)
                    await previous.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        public async Task CommandJournalHandoffPublicationCollisionLeavesTheDrainedPairRecoverableAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CommandJournalHandoffPublicationCollisionLeavesTheDrainedPairRecoverableAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-handoff-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            string previousPath = Path.Combine(directory, "previous.journal");
            string nextPath = Path.Combine(directory, "next.journal");
            string previousBaseline = Path.ChangeExtension(previousPath, ".baseline");
            string nextBaseline = Path.ChangeExtension(nextPath, ".baseline");
            CommandJournalRecording previous = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                previous = await live.Log.StartRecoverableCommandJournalRecordingAsync(previousPath, previousBaseline,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.55f);
                live.Update(0.125);
                double durableClock = live.ClockTime;
                await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => live.Log.HandoffCommandJournalRecordingAsync(previous, nextPath, nextBaseline, new CancellationToken(true))).ConfigureAwait(false);
                Assert.IsTrue(previous.RecordingActive, "A canceled request before drain does not close the old writer.");
                const string existing = "occupied baseline destination";
                await File.WriteAllTextAsync(nextBaseline, existing, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<IOException>(() => live.Log.HandoffCommandJournalRecordingAsync(previous, nextPath, nextBaseline, token)).ConfigureAwait(false);
                Assert.IsFalse(previous.RecordingActive, "The cleanly drained writer did not resume after publication failed.");
                Assert.IsTrue((await previous.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                Assert.IsFalse(File.Exists(nextPath));
                Assert.AreEqual(existing, await File.ReadAllTextAsync(nextBaseline, token).ConfigureAwait(false));
                Assert.HasCount(3, Directory.GetFiles(directory));

                live.PlayerLocomotive.SetTrainBrakeValue(0.8f);
                Simulation retained = await RecoverHandoffPairAsync(live, previousPath, previousBaseline, token).ConfigureAwait(false);
                Assert.IsTrue(PlayHandoffBatch(retained));
                Assert.AreEqual(durableClock, retained.ClockTime);
                Assert.AreEqual(0.55f, retained.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsFalse(PlayHandoffBatch(retained));
            }
            finally
            {
                if (previous != null)
                    await previous.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CommandJournalHandoffRejectsAnActiveBrakeHoldWithoutEndingItAsync(bool checkThrottlePreflight)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CommandJournalHandoffRejectsAnActiveBrakeHoldWithoutEndingItAsync), [checkThrottlePreflight], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"brake-handoff-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            string previousPath = Path.Combine(directory, "previous.journal");
            string nextPath = Path.Combine(directory, "next.journal");
            string previousBaseline = Path.ChangeExtension(previousPath, ".baseline");
            string nextBaseline = Path.ChangeExtension(nextPath, ".baseline");
            CommandJournalRecording previous = null;
            CommandJournalRecording next = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.SetTrainBrakeValue(0.25f);
                previous = await live.Log.StartRecoverableCommandJournalRecordingAsync(previousPath, previousBaseline,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                locomotive.StartTrainBrakeIncrease(null);
                live.Update(0.125);
                TrainBrakeCaptureState held = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
                Assert.IsNotNull(held.Started);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(previous, nextPath, nextBaseline, token)).ConfigureAwait(false);
                Assert.IsTrue(previous.RecordingActive);
                Assert.HasCount(2, Directory.GetFiles(directory));
                live.Update(0.125);
                TrainBrakeCaptureState continued = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
                Assert.AreSame(held.Started, continued.Started);
                Assert.IsGreaterThan(held.Current.Motion.CurrentValue, continued.Current.Motion.CurrentValue);
                locomotive.StopTrainBrakeIncrease();
                TrainBrakeCaptureState stopped = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
                Assert.IsNull(stopped.Started);
                if (checkThrottlePreflight)
                {
                    // Exercise the baseline guard independently of the keyboard handler's invalidation.
                    locomotive.ThrottleController.StartIncrease();
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(previous, nextPath, nextBaseline, token)).ConfigureAwait(false);
                    Assert.IsTrue(previous.RecordingActive);
                    Assert.IsFalse(previous.RecordingFailed);
                    Assert.HasCount(2, Directory.GetFiles(directory));
                    locomotive.ThrottleController.StopIncrease();
                }
                next = await live.Log.HandoffCommandJournalRecordingAsync(previous, nextPath, nextBaseline, token).ConfigureAwait(false);
                Assert.IsTrue((await next.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation retained = await RecoverHandoffPairAsync(live, previousPath, previousBaseline, token).ConfigureAwait(false);
                Assert.IsTrue(PlayHandoffBatch(retained));
                TrainBrakeCaptureState replayed = await CaptureBrakeAsync(retained.PlayerLocomotive).ConfigureAwait(false);
                Assert.IsNull(replayed.Started);
                AssertBrakeMotion(stopped.Current.Motion, replayed.Current.Motion);
                Assert.IsFalse(PlayHandoffBatch(retained));

                Simulation successor = await RecoverHandoffPairAsync(live, nextPath, nextBaseline, token).ConfigureAwait(false);
                TrainBrakeCaptureState restored = await CaptureBrakeAsync(successor.PlayerLocomotive).ConfigureAwait(false);
                Assert.IsNull(restored.Started);
                AssertBrakeMotion(stopped.Current.Motion, restored.Current.Motion);
                Assert.IsFalse(PlayHandoffBatch(successor));
            }
            finally
            {
                if (next != null)
                    await next.StopAsync().ConfigureAwait(false);
                if (previous != null)
                    await previous.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, true);
            }
        }

        private static async Task<Simulation> RecoverHandoffPairAsync(Simulation live, string journal, string baseline, CancellationToken token)
        {
            (Simulation replay, bool incomplete) = await StartupRecoveryOperation()(journal, baseline, InitializeAsync, token).ConfigureAwait(false);
            Assert.IsFalse(incomplete);
            return replay;

            async Task<Simulation> InitializeAsync(ProfileSelectionsModel selections, CancellationToken cancellationToken)
            {
                Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
                fresh.SetExplore(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(selections.WagonSetId), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
                fresh.GamePaused = false;
                return fresh;
            }
        }

        private static bool PlayHandoffBatch(Simulation simulator)
        {
            if (!JournalOperation<Func<bool>>(simulator.Log, "BeginNextBrakeJournalBatch")())
                return false;
            ReplayPlaybackState status = simulator.Update(1).Status;
            // Large durable batches can take several updates to replay within the scheduler's work budget.
            for (int update = 0; update < 32 && status == ReplayPlaybackState.Running; update++)
                status = simulator.Update(0).Status;
            Assert.AreEqual(ReplayPlaybackState.Complete, status);
            return true;
        }
    }
}
