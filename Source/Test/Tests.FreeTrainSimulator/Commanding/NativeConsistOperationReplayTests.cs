using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task JournalLeadTransferRebindsBrakeAndThrottleAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(JournalLeadTransferRebindsBrakeAndThrottleAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-lead-transfer-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) afterTransfer = RetainedPair(directory.FullName, "0003");
            (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "0004");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartConsistOperationsAsync(directory.FullName, false, false,
                    """
                    ORTSTractionCutOffRelay ( Manual )
                    DieselUsedPerHourAtIdle ( 3600l )
                    EngineControllers (
                        Throttle ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )
                        Brake_Engine ( 0 1 0.1 0 NumNotches ( 2
                            Notch ( 0 1 EngineBrakesControllerReleaseStart )
                            Notch ( 1 0 EngineBrakesControllerApplyStart )
                        ) )
                        Brake_Train ( 0 1 0.1 0 NumNotches ( 3
                            Notch ( 0 0 TrainBrakesControllerReleaseStart )
                            Notch ( 0.1 1 TrainBrakesControllerApplyStart )
                            Notch ( 1 0 TrainBrakesControllerEmergencyStart )
                        ) )
                    )
                    """, token).ConfigureAwait(false);
                MSTSDieselLocomotive original = (MSTSDieselLocomotive)live.PlayerLocomotive;
                MSTSDieselLocomotive target = (MSTSDieselLocomotive)original.Train.Cars[1];
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.RequestCabChange(static () => { });
                Assert.AreSame(target, live.PlayerLocomotive);
                Assert.IsTrue(recording.RecordingActive);
                Guid transferred = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(transferred));
                target.SetTrainBrakeValue(0.5f);
                target.SetThrottlePercentWithSound(25);
                Assert.AreEqual(0.5f, target.TrainBrakeController.IntermediateValue);
                Assert.AreEqual(0.25f, target.ThrottleController.CurrentValue);
                live.Update(0.01);
                Guid controls = Guid.NewGuid();
                float[] afterControlStep = CaptureDieselPair(live);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(controls));
                target.SetThrottlePercentWithSound(0);
                original.EngineBrakeController.UpdateValue = 1;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                original.EngineBrakeController.UpdateValue = 0;
                float fuel = original.FuelController.CurrentValue;
                original.DieselLevelL = -0.01f;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                original.FuelController.SetValue(fuel);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.JournalPath));
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                float[] beforeDebit = CaptureDieselPair(live);
                Assert.IsGreaterThan(0, beforeDebit[1]);
                Assert.IsGreaterThan(0, beforeDebit[5]);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, afterTransfer.JournalPath, afterTransfer.BaselinePath, token).ConfigureAwait(false);
                live.Update(0.05);
                float[] afterDebit = CaptureDieselPair(live);
                Assert.IsLessThan(beforeDebit[0], afterDebit[0]);
                Assert.IsLessThan(beforeDebit[4], afterDebit[4]);
                Assert.AreEqual(0f, afterDebit[1]);
                Assert.AreEqual(0f, afterDebit[5]);
                Guid debit = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(debit));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    Simulation replay = await RestoreMarkerAsync(transferred, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreSame(replay.OriginalPlayerTrain.Cars[1], replay.PlayerLocomotive);
                    Assert.AreEqual(0f, replay.PlayerLocomotive.ThrottleController.CurrentValue);

                    replay = await RestoreMarkerAsync(controls, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreSame(replay.OriginalPlayerTrain.Cars[1], replay.PlayerLocomotive);
                    Assert.AreSequenceEqual(afterControlStep, CaptureDieselPair(replay));

                    replay = await RestoreMarkerAsync(debit, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreSequenceEqual(afterDebit, CaptureDieselPair(replay));
                }

                Simulation fromNewLead = await RestoreMarkerAsync(debit, 3).ConfigureAwait(false);
                Assert.AreSame(fromNewLead.OriginalPlayerTrain.Cars[1], fromNewLead.PlayerLocomotive);
                Assert.AreSequenceEqual(beforeDebit, CaptureDieselPair(fromNewLead));
                await CommandJournalRecovery.AdvanceToMarkerAsync(fromNewLead, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(afterDebit, CaptureDieselPair(fromNewLead));

                Task<Simulation> RestoreMarkerAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync(
                    [root, successor, afterTransfer], marker, null, segment, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        private static float[] CaptureDieselPair(Simulation simulator)
        {
            PropertyInfo pendingFuel = typeof(MSTSDieselLocomotive).GetProperty("PendingFuelConsumption", BindingFlags.Instance | BindingFlags.NonPublic);
            return simulator.OriginalPlayerTrain.Cars.Cast<MSTSDieselLocomotive>().SelectMany(diesel => new[]
            {
                diesel.FuelController.CurrentValue, (float)pendingFuel.GetValue(diesel), diesel.TrainBrakeController.CurrentValue, diesel.ThrottleController.CurrentValue,
            }).ToArray();
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task StationaryUncouplingReplaysFromOriginAndPreSplitHandoffAsync(bool passiveRear)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(StationaryUncouplingReplaysFromOriginAndPreSplitHandoffAsync), [passiveRear], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-uncouple-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) preSplit = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) rejected = RetainedPair(directory.FullName, "0003");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartConsistOperationsAsync(directory.FullName, false, passiveRear, token).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.05);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, preSplit.JournalPath, preSplit.BaselinePath, token).ConfigureAwait(false);
                Guid before = Guid.NewGuid();
                Guid after = Guid.NewGuid();
                Guid nextStep = Guid.NewGuid();
                Train original = live.OriginalPlayerTrain;
                TrainCar front = original.Cars[0];
                TrainCar rear = original.Cars[1];
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(before));
                Assert.IsFalse(live.Log.RequestUncouple(rear, front, static () => Assert.Fail("A reversed edge must not take over input.")));
                Assert.IsTrue(live.Log.RequestUncouple(front, rear, static () => { }));
                Assert.HasCount(1, live.Log.ReplayHistory.OfType<ReplayEntry<UncoupleRequest>>());
                if (!passiveRear)
                {
                    Assert.AreNotSame(original, rear.Train);
                    Assert.IsTrue(recording.RecordingFailed);
                    Assert.IsFalse(live.Log.CaptureJournalSaveMarker(after));
                    return;
                }
                Assert.IsTrue(recording.RecordingActive);
                int detachedNumber = rear.Train.Number;
                double splitClock = live.ClockTime;
                string[] atSplit = CaptureSplit(live, detachedNumber);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(after));
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, rejected.JournalPath, rejected.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(rejected.JournalPath));
                Assert.IsFalse(File.Exists(rejected.BaselinePath));
                live.Update(0);
                live.Update(0.05);
                string[] afterStep = CaptureSplit(live, detachedNumber);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(nextStep));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    Simulation replay = await RestoreMarkerAsync(before, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(splitClock, replay.ClockTime);
                    Assert.HasCount(2, replay.OriginalPlayerTrain.Cars);

                    replay = await RestoreMarkerAsync(after, segment).ConfigureAwait(false);
                    Assert.IsGreaterThan(detachedNumber, Train.TotalNumber);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(splitClock, replay.ClockTime);
                    Assert.AreSequenceEqual(atSplit, CaptureSplit(replay, detachedNumber));

                    replay = await RestoreMarkerAsync(nextStep, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(live.ClockTime, replay.ClockTime);
                    Assert.AreSequenceEqual(afterStep, CaptureSplit(replay, detachedNumber));
                }

                Simulation collision = await RestoreMarkerAsync(after, 2).ConfigureAwait(false);
                collision.TrainDictionary.Add(detachedNumber, collision.OriginalPlayerTrain);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(collision, token)).ConfigureAwait(false);
                Assert.HasCount(2, collision.OriginalPlayerTrain.Cars);

                Simulation takeover = await RestoreMarkerAsync(after, 2).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(takeover, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => takeover.Log.BranchRecoveredCommandJournalAsync(rejected.JournalPath, rejected.BaselinePath, Guid.NewGuid(), token)).ConfigureAwait(false);
                Assert.IsFalse(takeover.Log.ReplayOwnsInput);
                Assert.IsFalse(File.Exists(rejected.JournalPath));
                Assert.IsFalse(File.Exists(rejected.BaselinePath));

                Task<Simulation> RestoreMarkerAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, preSplit], marker, null, segment, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static string[] CaptureSplit(Simulation simulator, int detachedNumber)
            {
                Train original = simulator.OriginalPlayerTrain;
                Train detached = simulator.Trains.Single(train => train.Number == detachedNumber);
                Assert.AreSame(original, simulator.PlayerLocomotive.Train);
                Assert.AreSame(simulator.PlayerLocomotive, original.LeadLocomotive);
                PropertyInfo splitLink = typeof(Train).GetProperty("UncoupledFrom", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.AreSame(detached, splitLink.GetValue(original));
                Assert.AreSame(original, splitLink.GetValue(detached));
                Assert.AreEqual(TrainType.Static, detached.TrainType);
                Assert.IsNull(detached.LeadLocomotive);
                Assert.HasCount(1, original.Cars);
                Assert.HasCount(1, detached.Cars);
                Assert.AreSame(detached, detached.Cars[0].Train);
                Assert.IsFalse(detached.Cars[0].BrakeSystem.FrontBrakeHoseConnected);
                TrackCircuitSection section = original.OccupiedTrack.Single();
                Assert.AreSame(section, detached.OccupiedTrack.Single());
                Assert.HasCount(2, section.CircuitState.TrainsOccupying());
                return [.. new[] { original, detached }.Select(train => FormattableString.Invariant(
                    $"{train.Number}:{train.Name}:{train.Cars[0].CarID}:{train.PresentPosition[Direction.Forward].Offset:R}:{train.PresentPosition[Direction.Backward].Offset:R}:{train.SpeedMpS:R}:{train.Cars[0].BrakeSystem.BrakeLine1PressurePSI:R}")),
                    .. new[] { Direction.Forward, Direction.Backward }.SelectMany(direction => section.CircuitState.TrainsOccupying(direction)
                        .OrderBy(row => row.Train.Number).Select(row => $"{section.Index}:{row.Train.Number}:{row.Direction}:{direction}"))];
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task JournalCabChangePreservesTheOriginalControllerAsync(bool transferLocomotive)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(JournalCabChangePreservesTheOriginalControllerAsync), [transferLocomotive], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cab-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live;
                if (transferLocomotive)
                    live = await StartConsistOperationsAsync(directory.FullName, true, token).ConfigureAwait(false);
                else
                {
                    SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, directory.FullName);
                    string stockDirectory = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine");
                    string engineFile = Path.Combine(stockDirectory, "BridgeEngine.eng");
                    string engine = await File.ReadAllTextAsync(engineFile, token).ConfigureAwait(false);
                    await File.WriteAllTextAsync(engineFile, engine.Replace("MaxDieselLevel ( 100l )", "MaxDieselLevel ( 100l ) CabView ( Test.cvf )", StringComparison.Ordinal), token).ConfigureAwait(false);
                    string cabDirectory = Directory.CreateDirectory(Path.Combine(stockDirectory, "CABVIEW")).FullName;
                    await File.WriteAllTextAsync(Path.Combine(cabDirectory, "Test.cvf"), "SIMISA@@@@@@@@@@JINX0h0t______\n\nTr_CabViewFile ( Position ( 0 0 0 ) Direction ( 0 0 0 ) CabViewControls ( 0 ) )", token).ConfigureAwait(false);
                    await File.WriteAllTextAsync(Path.Combine(cabDirectory, "Test_rv.cvf"), "SIMISA@@@@@@@@@@JINX0h0t______\n\nTr_CabViewFile ( Position ( 0 0 0 ) Direction ( 0 180 0 ) CabViewControls ( 0 ) )", token).ConfigureAwait(false);

                    live = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
                    live.SetExplore(await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false), fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
                    live.Start(token);
                    live.GamePaused = false;
                    Assert.IsTrue(live.PlayerLocomotive.HasFrontCab);
                    Assert.IsTrue(live.PlayerLocomotive.HasRearCab);
                }

                MSTSLocomotive player = live.PlayerLocomotive;
                Assert.IsFalse(player.UsingRearCab);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Guid beforeTransfer = Guid.Empty;
                if (transferLocomotive)
                {
                    beforeTransfer = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(beforeTransfer));
                    recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                }
                else
                {
                    int notifications = 0;
                    live.Log.SetCabChangedNotifier(() => notifications++);
                    CabView rearCab = player.CabViews[CabViewType.Rear];
                    live.Log.RequestCabChange(() => player.CabViews[CabViewType.Rear] = null);
                    Assert.IsFalse(player.UsingRearCab);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.AreEqual(0, notifications);
                    player.CabViews[CabViewType.Rear] = rearCab;

                    System.Reflection.PropertyInfo cab3D = typeof(MSTSLocomotive).GetProperty(nameof(MSTSLocomotive.CabView3D));
                    cab3D.SetValue(player, new CabView3D(null, [], null, CabViewType.Front, null));
                    live.Log.RequestCabChange(static () => Assert.Fail("A no-op must not request takeover."));
                    Assert.IsFalse(player.UsingRearCab);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.AreEqual(0, notifications);
                    cab3D.SetValue(player, null);
                    live.Log.SetCabChangedNotifier(null);
                }
                live.Log.RequestCabChange(static () => { });
                if (transferLocomotive)
                {
                    Assert.AreNotSame(player, live.PlayerLocomotive);
                    Assert.IsFalse(recording.RecordingActive);
                    Assert.HasCount(1, live.Log.ReplayHistory.OfType<ReplayEntry<CabChangeRequest>>());
                    Assert.IsFalse(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                    await AssertCabAsync(beforeTransfer, 1, false).ConfigureAwait(false);
                    return;
                }

                Assert.AreSame(player, live.PlayerLocomotive);
                Assert.IsTrue(player.UsingRearCab);
                Guid rearMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(rearMarker));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid rearSuccessor = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(rearSuccessor));
                live.Log.RequestCabChange(static () => { });
                Assert.AreSame(player, live.PlayerLocomotive);
                Assert.IsFalse(player.UsingRearCab);
                Guid frontMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(frontMarker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                await AssertCabAsync(rearMarker, 1, true).ConfigureAwait(false);
                await AssertCabAsync(rearSuccessor, 2, true).ConfigureAwait(false);
                await AssertCabAsync(frontMarker, 1, false).ConfigureAwait(false);
                await AssertCabAsync(frontMarker, 2, false).ConfigureAwait(false);

                Simulation changed = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], rearMarker, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                MSTSLocomotive changedTarget = changed.PlayerLocomotive;
                changedTarget.CabViews[CabViewType.Rear] = null;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changed, token)).ConfigureAwait(false);
                Assert.AreSame(changedTarget, changed.PlayerLocomotive);
                Assert.IsFalse(changedTarget.UsingRearCab);

                async Task AssertCabAsync(Guid marker, int segment, bool usingRearCab)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    MSTSLocomotive target = replay.PlayerLocomotive;
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreSame(target, replay.PlayerLocomotive);
                    Assert.AreSame(target, replay.OriginalPlayerTrain.LeadLocomotive);
                    Assert.AreEqual(usingRearCab, target.UsingRearCab);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(true, false)]
        [DataRow(true, true)]
        [DataRow(false, false)]
        [DataRow(false, true)]
        public async Task ConsistOperationsReplayOnlyExactOriginTargetsAsync(bool changeCab, bool mismatch)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ConsistOperationsReplayOnlyExactOriginTargetsAsync), [changeCab, mismatch], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateDirectory(Path.Combine("TestResults", "consist-replay-" + Guid.NewGuid().ToString("N")));
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                Simulation live = await StartConsistOperationsAsync(directory.FullName, false, token).ConfigureAwait(false);
                string path = Path.Combine(directory.FullName, "consist" + FileNameExtensions.ReplayFile);
                _ = live.Log.CaptureReplaySave(Path.Combine(directory.FullName, "before" + FileNameExtensions.ReplayFile), live.ClockTime);
                live.Update(0.05);
                Train train = live.PlayerLocomotive.Train;
                TrainCar front = train.Cars[0];
                TrainCar rear = train.Cars[1];
                if (changeCab)
                {
                    live.Log.RequestCabChange(() => { });
                    Assert.AreSame(rear, live.PlayerLocomotive);
                    Assert.AreSame(rear, train.LeadLocomotive);
                    Assert.AreEqual(rear.CarID, live.Log.ReplayHistory.OfType<ReplayEntry<CabChangeRequest>>().Single().Payload.TargetCarId);
                }
                else
                {
                    live.Log.RequestUncouple(front, rear, () => { });
                    Assert.AreSame(front, train.Cars.Single());
                    Assert.AreNotSame(train, rear.Train);
                    Assert.AreEqual(TrainType.Static, rear.Train.TrainType);
                    Assert.IsFalse(rear.BrakeSystem.FrontBrakeHoseConnected);
                    Assert.AreEqual(rear.CarID, live.Log.ReplayHistory.OfType<ReplayEntry<UncoupleRequest>>().Single().Payload.RearCarId);
                }

                double clockTime = live.ClockTime;
                await live.Log.CaptureReplaySave(path, clockTime).PublishAsync(token).ConfigureAwait(false);
                Simulation replay = await StartConsistOperationsAsync(directory.FullName, mismatch, token).ConfigureAwait(false);
                replay.Update(0.05);
                train = replay.PlayerLocomotive.Train;
                front = train.Cars[0];
                rear = train.Cars[1];
                await replay.Log.LoadReplayHistoryAsync(path, clockTime, token).ConfigureAwait(false);
                Assert.AreEqual(-1, replay.Log.FindReplayCheckpoint(_ => true));
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Log.PrepareManualReplay(1));
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);

                if (mismatch)
                {
                    Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(0, ReplayWaitMode.Accelerated));
                    Assert.AreSame(front, replay.PlayerLocomotive);
                    Assert.AreSequenceEqual(new[] { front, rear }, train.Cars);
                }
                else
                {
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0, ReplayWaitMode.Accelerated).Status);
                    Assert.AreSame(changeCab ? rear : front, replay.PlayerLocomotive);
                    Assert.HasCount(changeCab ? 2 : 1, train.Cars);
                    Assert.AreSame(replay.PlayerLocomotive, train.LeadLocomotive);
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ConsistOperationsRemainLiveAfterResumeWithoutPublishingAsync(bool changeCab)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ConsistOperationsRemainLiveAfterResumeWithoutPublishingAsync), [changeCab], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateDirectory(Path.Combine("TestResults", "consist-resume-" + Guid.NewGuid().ToString("N")));
            try
            {
                Simulation simulator = await StartConsistOperationsAsync(directory.FullName, false, TestContext.CancellationToken).ConfigureAwait(false);
                simulator.Log.NoteSnapshotResume();
                Train train = simulator.PlayerLocomotive.Train;
                TrainCar front = train.Cars[0];
                TrainCar rear = train.Cars[1];
                IReplayEntry suffix = BeginQueuedReplay(simulator);
                static void rejectTakeover() => Assert.Fail("A rejected edge must not take over replay.");
                Assert.IsFalse(simulator.Log.RequestUncouple(null, rear, rejectTakeover));
                Assert.IsFalse(simulator.Log.RequestUncouple(front, null, rejectTakeover));
                Assert.IsFalse(simulator.Log.RequestUncouple(rear, front, rejectTakeover));
                Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
                Assert.IsTrue(simulator.Log.ReplayOwnsInput);

                if (changeCab)
                {
                    simulator.Log.RequestCabChange(() => { });
                    Assert.AreSame(rear, simulator.PlayerLocomotive);
                }
                else
                {
                    simulator.Log.RequestUncouple(front, rear, () => { });
                    Assert.AreSame(front, train.Cars.Single());
                }
                Assert.IsFalse(simulator.Log.ReplayOwnsInput);
                Assert.IsEmpty(simulator.Log.ReplayHistory.OfType<ReplayEntry<CabChangeRequest>>());
                Assert.IsEmpty(simulator.Log.ReplayHistory.OfType<ReplayEntry<UncoupleRequest>>());
                string path = Path.Combine(directory.FullName, "resumed" + FileNameExtensions.ReplayFile);
                Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave(path, simulator.ClockTime));
            }
            finally
            {
                directory.Delete(true);
            }
        }

        private Task<Simulation> StartConsistOperationsAsync(string contentRoot, bool flipRear, CancellationToken token) => StartConsistOperationsAsync(contentRoot, flipRear, false, token);

        private Task<Simulation> StartConsistOperationsAsync(string contentRoot, bool flipRear, bool passiveRear, CancellationToken token) => StartConsistOperationsAsync(contentRoot, flipRear, passiveRear, string.Empty, token);

        private async Task<Simulation> StartConsistOperationsAsync(string contentRoot, bool flipRear, bool passiveRear, string engineOptions, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            string stockDirectory = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine");
            string enginePath = Path.Combine(stockDirectory, "BridgeEngine.eng");
            string engine = await File.ReadAllTextAsync(enginePath, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(enginePath, engine.Replace("MaxDieselLevel ( 100l )", $"MaxDieselLevel ( 100l ) CabView ( Test.cvf ) {engineOptions}", StringComparison.Ordinal), token).ConfigureAwait(false);
            string cabDirectory = Directory.CreateDirectory(Path.Combine(stockDirectory, "CABVIEW")).FullName;
            await File.WriteAllTextAsync(Path.Combine(cabDirectory, "Test.cvf"), "SIMISA@@@@@@@@@@JINX0h0t______\n\nTr_CabViewFile ( Position ( 0 0 0 ) Direction ( 0 0 0 ) CabViewControls ( 0 ) )", token).ConfigureAwait(false);
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            string rearCar = passiveRear ? "Wagon ( UiD ( 1 ) WagonData ( SplitCar BridgeEngine ) )"
                : $"Engine ( UiD ( 1 ) {(flipRear ? "Flip ( ) " : string.Empty)}EngineData ( BridgeEngine BridgeEngine ) )";
            if (passiveRear)
            {
                await File.WriteAllTextAsync(Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "SplitCar.wag"), """
                    SIMISA@@@@@@@@@@JINX0D0t______
                    Wagon ( SplitCar
                        Type ( Freight )
                        Size ( 3m 4m 8m )
                        Mass ( 20t )
                        WheelRadius ( 0.5m )
                        NumWheels ( 4 )
                        BrakeSystemType ( Air_single_pipe )
                        BrakeEquipmentType ( "Triple_valve, Auxilary_reservoir, Handbrake" )
                        MaxBrakeForce ( 20kN )
                    )
                    """, token).ConfigureAwait(false);
            }
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )",
                "EngineData ( BridgeEngine BridgeEngine ) )\n" + rearCar, StringComparison.Ordinal), token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            simulator.SetExplore(await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false), fixture.ConsistFile,
                TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            foreach (MSTSLocomotive locomotive in simulator.PlayerLocomotive.Train.Cars.OfType<MSTSLocomotive>())
                Assert.IsTrue(locomotive.HasFrontCab);
            simulator.Update(0.05);
            return simulator;
        }
    }
}
