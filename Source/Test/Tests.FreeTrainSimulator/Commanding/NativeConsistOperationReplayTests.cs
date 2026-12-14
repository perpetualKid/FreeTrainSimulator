using System;
using System.IO;
using System.Linq;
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

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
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
                    live = await StartConsistOperationsAsync(directory.FullName, false, token).ConfigureAwait(false);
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

                Simulation changed = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], rearMarker,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                MSTSLocomotive changedTarget = changed.PlayerLocomotive;
                changedTarget.CabViews[CabViewType.Rear] = null;
                Assert.ThrowsExactly<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarker(changed, token));
                Assert.AreSame(changedTarget, changed.PlayerLocomotive);
                Assert.IsFalse(changedTarget.UsingRearCab);

                async Task AssertCabAsync(Guid marker, int segment, bool usingRearCab)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    MSTSLocomotive target = replay.PlayerLocomotive;
                    CommandJournalRecovery.AdvanceToMarker(replay, token);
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
                    Assert.AreEqual(changeCab ? 2 : 1, train.Cars.Count);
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
                Action rejectTakeover = () => Assert.Fail("A rejected edge must not take over replay.");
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

        private async Task<Simulation> StartConsistOperationsAsync(string contentRoot, bool flipRear, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", $$"""
                EngineData ( BridgeEngine BridgeEngine ) )
                Engine ( UiD ( 1 ) {{(flipRear ? "Flip ( ) " : string.Empty)}}EngineData ( BridgeEngine BridgeEngine ) )
                """, StringComparison.Ordinal), token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            simulator.SetExplore(await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false), fixture.ConsistFile,
                TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            foreach (MSTSLocomotive locomotive in simulator.PlayerLocomotive.Train.Cars.Cast<MSTSLocomotive>())
                locomotive.CabViews[CabViewType.Front] = new CabView(null, [new ViewPoint()], null, CabViewType.Front);
            simulator.Update(0.05);
            return simulator;
        }
    }
}
