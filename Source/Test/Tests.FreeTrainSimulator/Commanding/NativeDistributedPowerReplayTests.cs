using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task DistributedPowerReplaysNativeConsistOperationsFromOriginAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DistributedPowerReplaysNativeConsistOperationsFromOriginAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-dpu-replay-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                Simulation simulator = await CreateDistributedPowerExploreAsync(directory.FullName, token).ConfigureAwait(false);
                MSTSLocomotiveViewer cabViewer = CreateRefillViewer(simulator, out Viewer viewer);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    Train train = simulator.PlayerLocomotive.Train;
                    Assert.HasCount(2, train.Cars);
                    MSTSLocomotive rear = (MSTSLocomotive)train.Cars[1];
                    CabViewDiscreteRenderer brake = CreateCabPointerControl(viewer, CabViewControlType.Orts_DistributedPower_Brake, CabViewControlStyle.While_Pressed, out _);
                    double origin = simulator.ClockTime;

                    TriggerKey(viewer, UserCommand.ControlDistributedPowerMoveToBack, KeyEventType.KeyPressed);
                    Assert.AreEqual(RemoteControlGroup.RearGroupAsync, rear.RemoteControlGroup);
                    TriggerKey(viewer, UserCommand.ControlDistributedPOwerTraction, KeyEventType.KeyPressed);
                    Assert.AreEqual(DistributedPowerMode.Traction, train.DistributedPowerMode);
                    float firstStep = train.DPThrottlePercent;
                    Assert.IsGreaterThan(0f, firstStep);
                    TriggerKey(viewer, UserCommand.ControlDistributedIncrease, KeyEventType.KeyPressed);
                    float secondStep = train.DPThrottlePercent;
                    Assert.IsGreaterThan(firstStep, secondStep);
                    TriggerKey(viewer, UserCommand.ControlDistributedPowerDecrease, KeyEventType.KeyPressed);
                    Assert.AreEqual(firstStep, train.DPThrottlePercent, 0.01f);

                    simulator.Update(0.125);
                    brake.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    brake.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.AreEqual(DistributedPowerMode.Brake, train.DistributedPowerMode);
                    float initialBrake = train.DPDynamicBrakePercent;
                    Assert.IsGreaterThan(0f, initialBrake);
                    TriggerKey(viewer, UserCommand.ControlDistributedIncrease, KeyEventType.KeyPressed);
                    float increasedBrake = train.DPDynamicBrakePercent;
                    Assert.IsGreaterThan(initialBrake, increasedBrake);
                    Assert.AreEqual(0f, rear.ThrottlePercent);
                    simulator.Update(0.125);
                    TriggerKey(viewer, UserCommand.ControlDistributedPowerIdle, KeyEventType.KeyPressed);
                    TriggerKey(viewer, UserCommand.ControlDistributedPowerMoveToFront, KeyEventType.KeyPressed);
                    Assert.AreEqual(RemoteControlGroup.FrontGroupSync, rear.RemoteControlGroup);

                    simulator.Update(0.125);
                    double end = simulator.ClockTime;
                    string path = Path.Combine(directory.FullName, "distributed-power" + FileNameExtensions.ReplayFile);
                    CommandLog log = simulator.Log;
                    await log.CaptureReplaySave(path, end).PublishAsync(token).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                    Assert.AreSequenceEqual(new[]
                    {
                        DistributedPowerAction.MoveToBack, DistributedPowerAction.Traction, DistributedPowerAction.Increase,
                        DistributedPowerAction.Decrease, DistributedPowerAction.DynamicBrake, DistributedPowerAction.Increase,
                        DistributedPowerAction.Idle, DistributedPowerAction.MoveToFront,
                    }, log.ReplayHistory.OfType<ReplayEntry<DistributedPowerRequest>>().Select(entry => entry.Payload.Action).ToArray());
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));

                    Simulation playback = await CreateDistributedPowerExploreAsync(directory.FullName, token).ConfigureAwait(false);
                    Train playbackTrain = playback.PlayerLocomotive.Train;
                    TrainCar playbackRear = playbackTrain.Cars[1];
                    CommandLog playbackLog = playback.Log;
                    Assert.AreEqual(origin, playback.ClockTime);
                    await playbackLog.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                    playbackLog.PrepareManualReplay(0);
                    playbackLog.BeginReplay(false, 0);
                    playback.Update(0.0625);
                    Assert.AreEqual(RemoteControlGroup.RearGroupAsync, playbackRear.RemoteControlGroup);
                    Assert.AreEqual(firstStep, playbackTrain.DPThrottlePercent, 0.01f);
                    playback.Update(0.125);
                    Assert.AreEqual(DistributedPowerMode.Brake, playbackTrain.DistributedPowerMode);
                    Assert.AreEqual(increasedBrake, playbackRear.DynamicBrakePercent);
                    Assert.AreEqual(0f, playbackRear.ThrottlePercent);
                    Assert.AreEqual(ReplayPlaybackState.Complete, playback.Update(0.1875).Status);
                    Assert.AreEqual(DistributedPowerMode.Idle, playbackTrain.DistributedPowerMode);
                    Assert.AreEqual(RemoteControlGroup.FrontGroupSync, playbackRear.RemoteControlGroup);

                    await playbackLog.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                    playbackLog.NoteSnapshotResume();
                    Assert.ThrowsExactly<NotSupportedException>(() => playbackLog.CaptureReplaySave(path, playback.ClockTime));
                    playbackLog.ChangeDistributedPower(DistributedPowerAction.MoveToBack);
                    Assert.AreEqual(RemoteControlGroup.RearGroupAsync, playbackRear.RemoteControlGroup);

                    await playbackLog.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                    playback.ClockTime = origin;
                    playbackLog.PrepareManualReplay(0);
                    playbackLog.BeginReplay(false, 0);
                    InvalidDataException mismatch = Assert.ThrowsExactly<InvalidDataException>(() => playback.Update(0.0625));
                    Assert.Contains("recorded player consist and lead locomotive", mismatch.Message);
                    Assert.AreEqual(RemoteControlGroup.RearGroupAsync, playbackRear.RemoteControlGroup);
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private Task<Simulation> CreateDistributedPowerExploreAsync(string contentRoot, CancellationToken token) =>
            CreateDistributedPowerExploreAsync(contentRoot, string.Empty, token);

        private Task<Simulation> CreateDistributedPowerExploreAsync(string contentRoot, string batteryDefinition, CancellationToken token) =>
            CreateDistributedPowerExploreAsync(contentRoot, batteryDefinition, false, token);

        private async Task<Simulation> CreateDistributedPowerExploreAsync(string contentRoot, string batteryDefinition, bool vacuumTrailer, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            string enginePath = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
            string engine = await File.ReadAllTextAsync(enginePath, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(enginePath, engine.Replace("MaxDieselLevel ( 100l )", $$"""
                MaxDieselLevel ( 100l )
                {{batteryDefinition}}
                DieselEngineIdleRPM ( 150 )
                DieselEngineMaxRPM ( 1000 )
                EngineControllers (
                    Throttle ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )
                    Brake_Dynamic ( 0 1 0.1 0 NumNotches ( 4 Notch ( 0 0 Dummy ) Notch ( 0.25 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 1 0 Dummy ) ) )
                )
                """, StringComparison.Ordinal).Replace("Emergency_brake_reservoir\"", "Emergency_brake_reservoir, Handbrake\"", StringComparison.Ordinal), token).ConfigureAwait(false);
            string rearEngine = vacuumTrailer ? "VacuumEngine" : "BridgeEngine";
            if (vacuumTrailer)
            {
                string stockFolder = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", rearEngine);
                Directory.CreateDirectory(stockFolder);
                string rearDefinition = (await File.ReadAllTextAsync(enginePath, token).ConfigureAwait(false))
                    .Replace("BridgeEngine", rearEngine, StringComparison.Ordinal)
                    .Replace("Air_single_pipe", "Vacuum_single_pipe", StringComparison.Ordinal);
                await File.WriteAllTextAsync(Path.Combine(stockFolder, rearEngine + ".eng"), rearDefinition, token).ConfigureAwait(false);
            }
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", $$"""
                EngineData ( BridgeEngine BridgeEngine ) )
                Engine ( UiD ( 1 ) EngineData ( {{rearEngine}} {{rearEngine}} ) )
                """, StringComparison.Ordinal), token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            Train train = simulator.PlayerLocomotive.Train;
            foreach (TrainCar car in train.Cars)
                typeof(TrainCar).GetProperty(nameof(TrainCar.RemoteControlGroup)).SetValue(car, RemoteControlGroup.FrontGroupSync);
            ((MSTSLocomotive)train.Cars[0]).DistributedPowerUnitId = 0;
            ((MSTSLocomotive)train.Cars[1]).DistributedPowerUnitId = 1;
            simulator.PlayerLocomotive.SetDirection(MidpointDirection.Forward);
            return simulator;
        }
    }
}