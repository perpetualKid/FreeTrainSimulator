using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks.SubSystems;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow("", false)]
        public async Task FittedEndOfTrainControlsReplayNativeArmingAndEmergencyStatesAsync(string contentRoot, bool playback)
        {
            if (!NativeTestIsolation.IsWorkerProcess)
            {
                DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
                try
                {
                    // TrainCar binds to the first simulator in the process. Give each side its own clock.
                    string method = nameof(FittedEndOfTrainControlsReplayNativeArmingAndEmergencyStatesAsync);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, false], TestContext).ConfigureAwait(false);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, true], TestContext).ConfigureAwait(false);
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
                return;
            }

            CancellationToken token = TestContext.CancellationToken;
            string path = Path.Combine(contentRoot, "eot" + FileNameExtensions.ReplayFile);
            if (!playback)
            {
                Simulation live = await CreateEndOfTrainExploreAsync(contentRoot, token).ConfigureAwait(false);
                CommandLog log = live.Log;
                EndOfTrainDevice eot = live.OriginalPlayerTrain.EndOfTrainDevice;
                _ = log.CaptureReplaySave(Path.Combine(contentRoot, "checkpoint" + FileNameExtensions.ReplayFile), live.ClockTime);
                live.Update(0.25);

                live.OriginalPlayerTrain.EndOfTrainDevice = null;
                log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, RejectTakeover);
                live.OriginalPlayerTrain.EndOfTrainDevice = eot;
                log.RequestEndOfTrainControl(EndOfTrainControl.Disarm, RejectTakeover);
                log.RequestEndOfTrainControl(EndOfTrainControl.ArmTwoWay, RejectTakeover);
                log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, RejectTakeover);
                Assert.AreEqual(EndOfTrainState.Disarmed, eot.State);
                Assert.IsFalse(eot.EOTEmergencyBrakingOn);
                RequestAcceptedControl(EndOfTrainControl.CommTest, EndOfTrainState.Disarmed, false);
                log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, RejectTakeover);
                Assert.AreEqual(EndOfTrainState.CommTestOn, eot.State);
                AdvanceEndOfTrainClock(live, eot.CommTestDelayS, 0.25);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, eot.State);
                AdvanceEndOfTrainClock(live, eot.LocalTestDelayS - 0.25, 0.25);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, eot.State);
                log.RequestEndOfTrainControl(EndOfTrainControl.ArmTwoWay, RejectTakeover);
                live.Update(0.25);
                Assert.AreEqual(EndOfTrainState.ArmNow, eot.State);
                RequestAcceptedControl(EndOfTrainControl.ArmTwoWay, EndOfTrainState.ArmNow, false);
                RequestAcceptedControl(EndOfTrainControl.EmergencyBrake, EndOfTrainState.ArmedTwoWay, false);
                Assert.AreEqual(EndOfTrainState.ArmedTwoWay, eot.State);
                Assert.IsTrue(eot.EOTEmergencyBrakingOn);
                live.Update(0.25);
                Assert.IsTrue(eot.BrakeSystem.AngleCockBOpen);
                live.Update(0.25);
                RequestAcceptedControl(EndOfTrainControl.EmergencyBrake, EndOfTrainState.ArmedTwoWay, true);
                Assert.IsFalse(eot.EOTEmergencyBrakingOn);
                live.Update(0.25);
                Assert.IsFalse(eot.BrakeSystem.AngleCockBOpen);
                RequestAcceptedControl(EndOfTrainControl.Disarm, EndOfTrainState.ArmedTwoWay, false);
                Assert.AreEqual(EndOfTrainState.Disarmed, eot.State);
                await log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);

                void RequestAcceptedControl(EndOfTrainControl control, EndOfTrainState previousState, bool previousEmergency)
                {
                    int takeoverCount = 0;
                    log.RequestEndOfTrainControl(control, () =>
                    {
                        takeoverCount++;
                        Assert.AreEqual(previousState, eot.State);
                        Assert.AreEqual(previousEmergency, eot.EOTEmergencyBrakingOn);
                    });
                    Assert.AreEqual(1, takeoverCount);
                }
            }
            else
            {
                Simulation replay = await CreateEndOfTrainExploreAsync(contentRoot, token).ConfigureAwait(false);
                EndOfTrainDevice replayEot = replay.OriginalPlayerTrain.EndOfTrainDevice;
                double endpoint = replay.ClockTime + replayEot.CommTestDelayS + replayEot.LocalTestDelayS + 1;
                // Native disarm leaves the latch set. The recorded emergency request must set it, not toggle it.
                replayEot.InitializeLevel();
                replay.Log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, static () => { });
                replay.Log.RequestEndOfTrainControl(EndOfTrainControl.Disarm, static () => { });
                Assert.AreEqual(EndOfTrainState.Disarmed, replayEot.State);
                Assert.IsTrue(replayEot.EOTEmergencyBrakingOn);
                await replay.Log.LoadReplayHistoryAsync(path, endpoint, token).ConfigureAwait(false);
                EndOfTrainControlRequest[] requests = replay.Log.ReplayHistory.OfType<ReplayEntry<EndOfTrainControlRequest>>().Select(entry => entry.Payload).ToArray();
                Assert.AreSequenceEqual(
                    new (EndOfTrainControl, bool?)[]
                    {
                        (EndOfTrainControl.CommTest, null), (EndOfTrainControl.ArmTwoWay, null),
                        (EndOfTrainControl.EmergencyBrake, true), (EndOfTrainControl.EmergencyBrake, false), (EndOfTrainControl.Disarm, null),
                    }, requests.Select(request => (request.Control, request.EmergencyEnabled)).ToArray());
                Assert.IsTrue(requests.All(request => request.CarIndex == 1 && request.CarId == replayEot.CarID && request.StockPath == "REPLAYEOT/REPLAYEOT.EOT"));
                Assert.AreEqual(-1, replay.Log.FindReplayCheckpoint(_ => true));
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Log.PrepareManualReplay(1));
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);
                replay.Log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, RejectTakeover);
                Assert.IsTrue(replay.Log.ReplayOwnsInput);
                replay.Update(0.25);
                Assert.AreEqual(EndOfTrainState.CommTestOn, replayEot.State);
                // This cadence first observes comm expiry late (5.25s instead of 5s).
                AdvanceEndOfTrainClock(replay, replayEot.CommTestDelayS + replayEot.LocalTestDelayS - 0.25, 0.75);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, replayEot.State);
                replay.Update(0.25);
                Assert.AreEqual(EndOfTrainState.ArmedTwoWay, replayEot.State);
                Assert.IsTrue(replayEot.EOTEmergencyBrakingOn);
                replay.Update(0.25);
                Assert.IsTrue(replayEot.BrakeSystem.AngleCockBOpen);
                replay.Update(0.25);
                Assert.IsFalse(replayEot.EOTEmergencyBrakingOn);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0.25).Status);
                Assert.AreEqual(EndOfTrainState.Disarmed, replayEot.State);
                Assert.IsFalse(replayEot.BrakeSystem.AngleCockBOpen);

                await replay.Log.LoadReplayHistoryAsync(path, endpoint, token).ConfigureAwait(false);
                replay.Log.NoteSnapshotResume();
                Assert.ThrowsExactly<NotSupportedException>(() => replay.Log.CaptureReplaySave(path, replay.ClockTime));
            }

            static void RejectTakeover() => Assert.Fail("An absent device or rejected control must not take over replay.");
        }

        [TestMethod]
        [DataRow("missing")]
        [DataRow("position")]
        [DataRow("state")]
        public async Task FittedEndOfTrainReplayRejectsReceiverAndArmingMismatchesAsync(string mismatch)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(FittedEndOfTrainReplayRejectsReceiverAndArmingMismatchesAsync), [mismatch], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "eot-mismatch" + FileNameExtensions.ReplayFile);
                Simulation live = await CreateEndOfTrainExploreAsync(directory.FullName, token).ConfigureAwait(false);
                live.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, static () => { });
                await live.Log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);

                Simulation replay = await CreateEndOfTrainExploreAsync(directory.FullName, token).ConfigureAwait(false);
                EndOfTrainDevice eot = replay.OriginalPlayerTrain.EndOfTrainDevice;
                await replay.Log.LoadReplayHistoryAsync(path, live.ClockTime, token).ConfigureAwait(false);
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);
                switch (mismatch)
                {
                    case "missing": replay.OriginalPlayerTrain.EndOfTrainDevice = null; break;
                    case "position": replay.OriginalPlayerTrain.Cars.Reverse(); break;
                    case "state": eot.State = EndOfTrainState.ArmedTwoWay; break;
                }
                EndOfTrainState state = eot.State;
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(0));
                Assert.AreEqual(ReplayPlaybackState.Failed, replay.Log.Status);
                Assert.AreEqual(state, eot.State);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task FittedEndOfTrainControlsStillWorkAfterResumeWithoutPublishingAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(FittedEndOfTrainControlsStillWorkAfterResumeWithoutPublishingAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            try
            {
                Simulation simulator = await CreateEndOfTrainExploreAsync(directory.FullName, TestContext.CancellationToken).ConfigureAwait(false);
                simulator.Log.NoteSnapshotResume();
                simulator.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, static () => { });
                Assert.AreEqual(EndOfTrainState.CommTestOn, simulator.OriginalPlayerTrain.EndOfTrainDevice.State);
                Assert.IsEmpty(simulator.Log.ReplayHistory.OfType<ReplayEntry<EndOfTrainControlRequest>>());
                Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave(Path.Combine(directory.FullName, "resumed" + FileNameExtensions.ReplayFile), simulator.ClockTime));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("", false)]
        public async Task EndOfTrainRemovalAndMountReplayAgainstTheOriginalConsistAsync(string contentRoot, bool playback)
        {
            if (!NativeTestIsolation.IsWorkerProcess)
            {
                DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
                try
                {
                    string method = nameof(EndOfTrainRemovalAndMountReplayAgainstTheOriginalConsistAsync);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, false], TestContext).ConfigureAwait(false);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, true], TestContext).ConfigureAwait(false);
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
                return;
            }

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateEndOfTrainExploreAsync(contentRoot, token).ConfigureAwait(false);
            string replayPath = Path.Combine(contentRoot, "mount" + FileNameExtensions.ReplayFile);
            EndOfTrainDevice initial = simulator.OriginalPlayerTrain.EndOfTrainDevice;
            int carCount = simulator.OriginalPlayerTrain.Cars.Count;
            if (!playback)
            {
                Assert.IsFalse(simulator.Log.RequestEndOfTrainMount(true, initial.WagFilePath));
                Assert.IsFalse(simulator.Log.RequestEndOfTrainMount(false, Path.ChangeExtension(initial.WagFilePath, ".other")));
                Assert.IsEmpty(simulator.Log.ReplayHistory);
                Assert.IsTrue(simulator.Log.RequestEndOfTrainMount(false, initial.WagFilePath));
                Assert.IsNull(initial.Train);
                Assert.HasCount(carCount - 1, simulator.OriginalPlayerTrain.Cars);
                Assert.IsTrue(simulator.Log.RequestEndOfTrainMount(true, initial.WagFilePath));
                await simulator.Log.CaptureReplaySave(replayPath, simulator.ClockTime).PublishAsync(token).ConfigureAwait(false);
            }
            else
            {
                await simulator.Log.LoadReplayHistoryAsync(replayPath, simulator.ClockTime, token).ConfigureAwait(false);
                EndOfTrainMountRequest[] requests = simulator.Log.ReplayHistory.OfType<ReplayEntry<EndOfTrainMountRequest>>().Select(entry => entry.Payload).ToArray();
                Assert.HasCount(2, requests);
                Assert.AreEqual(false, requests[0].Mount);
                Assert.AreEqual(true, requests[1].Mount);
                simulator.Log.PrepareManualReplay(0);
                simulator.Log.BeginReplay(false, 0);
                simulator.Update(0);
                Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status);
                Assert.IsNull(initial.Train);
            }

            EndOfTrainDevice fitted = simulator.OriginalPlayerTrain.EndOfTrainDevice;
            Assert.AreNotSame(initial, fitted);
            Assert.AreSame(fitted, simulator.OriginalPlayerTrain.Cars[^1]);
            Assert.HasCount(carCount, simulator.OriginalPlayerTrain.Cars);
            Assert.AreEqual(EndOfTrainState.Disarmed, fitted.State);
        }

        private static DirectoryInfo CreateEndOfTrainReplayDirectory() => Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "eot-replay-" + Guid.NewGuid().ToString("N")));

        private static void AdvanceEndOfTrainClock(Simulation simulator, double seconds, double step)
        {
            for (double elapsed = 0; elapsed < seconds; elapsed += step)
                simulator.Update(Math.Min(step, seconds - elapsed));
        }

        private async Task<Simulation> CreateEndOfTrainExploreAsync(string contentRoot, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            string eotFolder = Path.Combine(fixture.ContentRoot, "Trains", "Orts_Eot", "ReplayEot");
            Directory.CreateDirectory(eotFolder);
            await File.WriteAllTextAsync(Path.Combine(eotFolder, "ReplayEot.eot"), """
                SIMISA@@@@@@@@@@JINX0D0t______
                Wagon ( ReplayEot
                    Type ( Freight )
                    Size ( 1m 1m 1m )
                    Mass ( 1t )
                    WheelRadius ( 0.3m )
                    NumWheels ( 2 )
                    BrakeSystemType ( Air_single_pipe )
                )
                ORTSEOT ( Level ( TwoWay ) )
                """, token).ConfigureAwait(false);
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", """
                EngineData ( BridgeEngine BridgeEngine ) )
                ORTSEOT ( UiD ( 1 ) EOTData ( ReplayEot ReplayEot ) )
                """, StringComparison.Ordinal), token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            Assert.IsNotNull(simulator.OriginalPlayerTrain.EndOfTrainDevice);
            return simulator;
        }
    }
}