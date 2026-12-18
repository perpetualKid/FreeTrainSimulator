using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.World;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task MovingJournalHandoffPreservesTractionSpeedOnFirstUpdateAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MovingJournalHandoffPreservesTractionSpeedOnFirstUpdateAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("moving-handoff-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) tip = RetainedPair(directory.FullName, "0002");
            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            CommandJournalRecording first = null;
            CommandJournalRecording second = null;
            try
            {
                first = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Assert.IsTrue(live.PlayerLocomotive.TryHandleRecordedReverserKey(true, () => { }));
                live.PlayerLocomotive.SetTrainBrakeValue(0);
                live.PlayerLocomotive.SetThrottlePercentWithSound(80);
                live.Weather.WindSpeed = new Microsoft.Xna.Framework.Vector2(3, 4);
                live.Weather.WindDirection = 0.5f;
                for (int step = 0; step < 32; step++)
                    live.Update(0.25);

                float cachedSpeed = live.PlayerLocomotive.AbsSpeedMpS;
                float windSpeed = live.PlayerLocomotive.Train.PhysicsWindSpeedMpS;
                float windDirection = live.PlayerLocomotive.Train.PhysicsWindDirectionDeg;
                Assert.AreEqual(5f, windSpeed);
                Assert.IsGreaterThan(0f, windDirection);
                Assert.IsGreaterThan(0.05f, cachedSpeed);
                Assert.AreNotEqual(Math.Abs(live.PlayerLocomotive.SpeedMpS), cachedSpeed, "The cached input must lag the current speed.");
                second = await live.Log.HandoffCommandJournalRecordingAsync(first, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                live.Update(0.125);
                Assert.IsTrue((await second.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation restored = await RecoverHandoffPairAsync(live, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                try
                {
                    Assert.AreEqual(cachedSpeed, restored.PlayerLocomotive.AbsSpeedMpS);
                    Assert.AreEqual(windSpeed, restored.PlayerLocomotive.Train.PhysicsWindSpeedMpS);
                    Assert.AreEqual(windDirection, restored.PlayerLocomotive.Train.PhysicsWindDirectionDeg);
                    restored.Log.TakeOverReplay();
                    restored.Update(0.125);
                    Assert.AreEqual(live.PlayerLocomotive.AbsTractionSpeedMpS, restored.PlayerLocomotive.AbsTractionSpeedMpS);
                    Assert.AreEqual(live.PlayerLocomotive.MotiveForceN, restored.PlayerLocomotive.MotiveForceN);
                    Assert.AreEqual(live.PlayerLocomotive.WindForceN, restored.PlayerLocomotive.WindForceN);
                    Assert.AreEqual(live.PlayerLocomotive.Train.SpeedMpS, restored.PlayerLocomotive.Train.SpeedMpS, 0.00001f);
                }
                finally
                {
                    restored.Stop();
                }
            }
            finally
            {
                if (second != null)
                    await second.StopAsync().ConfigureAwait(false);
                if (first != null)
                    await first.StopAsync().ConfigureAwait(false);
                live.Stop();
                directory.Delete(true);
            }
        }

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

                Type journalFile = typeof(CommandJournalRecording).Assembly.GetType("Orts.Simulation.Commanding.Journaling.JournalFile", true);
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

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task MovingTableStateBlocksRecoverableBaselinesWithoutDrainingAsync(bool occupied)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MovingTableStateBlocksRecoverableBaselinesWithoutDrainingAsync), [occupied], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-table-handoff-");
            string journal = Path.Combine(directory.FullName, "origin.journal");
            string baseline = Path.ChangeExtension(journal, ".baseline");
            string successor = Path.Combine(directory.FullName, "successor.journal");
            string successorBaseline = Path.ChangeExtension(successor, ".baseline");
            CommandJournalRecording recording = null;
            CommandJournalRecording next = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName).ConfigureAwait(false);
                TurnTable table = await AddJournalTestTableAsync(live, directory.FullName, token).ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live);

                SetTableState(true);
                InvalidOperationException startupError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(StartAsync).ConfigureAwait(false);
                Assert.Contains("moving tables", startupError.Message);
                Assert.IsFalse(File.Exists(journal));
                Assert.IsFalse(File.Exists(baseline));

                SetTableState(false);
                recording = await StartAsync().ConfigureAwait(false);
                SetTableState(true);
                InvalidOperationException handoffError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(
                    () => live.Log.HandoffCommandJournalRecordingAsync(recording, successor, successorBaseline, token)).ConfigureAwait(false);
                Assert.Contains("moving tables", handoffError.Message);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(recording.RecordingFailed);
                Assert.IsFalse(File.Exists(successor));
                Assert.IsFalse(File.Exists(successorBaseline));

                SetTableState(false);
                next = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor, successorBaseline, token).ConfigureAwait(false);
                Assert.IsTrue((await next.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Task<CommandJournalRecording> StartAsync() => live.Log.StartRecoverableCommandJournalRecordingAsync(
                    journal, baseline, Guid.NewGuid(), Guid.NewGuid(), selections, token);

                void SetTableState(bool unsupported)
                {
                    if (!occupied)
                        table.RotationDirection = unsupported ? Rotation.Clockwise : Rotation.None;
                    else if (unsupported)
                        table.TrainsOnMovingTable.Add(new TrainOnMovingTable(live.PlayerLocomotive.Train.Number, true, false, live.PlayerLocomotive.Train));
                    else
                        table.TrainsOnMovingTable.Clear();
                }
            }
            finally
            {
                if (next != null)
                    await next.StopAsync().ConfigureAwait(false);
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task MovingTableOccupancyStopsJournalButLeavesEarlierMarkerDurableAsync(bool updateBeforeSave)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MovingTableOccupancyStopsJournalButLeavesEarlierMarkerDurableAsync), [updateBeforeSave], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-table-journal-");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName).ConfigureAwait(false);
                TurnTable table = await AddJournalTestTableAsync(live, directory.FullName, token).ConfigureAwait(false);
                string path = Path.Combine(directory.FullName, "origin.journal");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(path, Path.ChangeExtension(path, ".baseline"),
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TrainOnMovingTable occupant = new TrainOnMovingTable(live.PlayerLocomotive.Train.Number, true, false, live.PlayerLocomotive.Train);
                table.TrainsOnMovingTable.Add(occupant);
                live.Log.HandleMovingTableInput(table, true, true, static () => { });
                Assert.IsFalse(table.ContinuousMotion);
                Assert.IsNull(live.ActiveMovingTable, "A rejected press must not activate an occupied table.");

                Task<bool> markerDurability = live.Log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid());
                while (!markerDurability.IsCompleted)
                {
                    live.Update(0);
                    await Task.Delay(1, token).ConfigureAwait(false);
                }
                Assert.IsTrue(await markerDurability.ConfigureAwait(false));

                live.ActiveMovingTable = table;
                if (updateBeforeSave)
                {
                    live.Update(0);
                    Assert.IsTrue(recording.RecordingFailed);
                }
                Assert.IsFalse(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                Assert.IsTrue(recording.RecordingFailed);
                Assert.IsFalse((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        private static async Task<TurnTable> AddJournalTestTableAsync(Simulation simulator, string directory, CancellationToken token)
        {
            string file = Path.Combine(directory, "turntables.dat");
            await File.WriteAllTextAsync(file, """
                SIMISA@@@@@@@@@@JINX0D0t______
                1
                Turntable ( WFile ( w+000000+000000.w ) UID ( 42 ) )
                """, token).ConfigureAwait(false);
            simulator.MovingTables.AddRange(MovingTableFile.ReadTurntableFile(file));
            return (TurnTable)simulator.MovingTables[0];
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
