using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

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
