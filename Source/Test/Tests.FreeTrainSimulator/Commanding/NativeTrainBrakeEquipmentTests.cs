using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.Brakes.MSTS;
using Orts.Simulation.RollingStocks.SubSystems.Brakes;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task TrainListTransferPreventsPublishingBrakeReplayForWrongTrainAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(TrainListTransferPreventsPublishingBrakeReplayForWrongTrainAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive original = simulator.PlayerLocomotive;
            Train selected = new Train();
            typeof(Train).GetProperty(nameof(Train.TrainType)).SetValue(selected, TrainType.Static);
            TrainCar next = RollingStock.Load(selected, original.WagFilePath);
            simulator.Log.RequestBrakeInitialization();
            Assert.HasCount(1, simulator.Log.ReplayHistory);

            simulator.TrainSwitcher.SelectedAsPlayer = selected;
            simulator.TrainSwitcher.ClickedSelectedAsPlayer = true;
            simulator.Update(0);
            // The simulation already switched targets, even though no viewer reports readiness in this fixture.
            Assert.AreSame(next, simulator.PlayerLocomotive);
            Assert.IsEmpty(simulator.Log.ReplayHistory);

            simulator.Log.RequestBrakeInitialization();
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("after-switch" + FileNameExtensions.ReplayFile, simulator.ClockTime));
        }

        [TestMethod]
        public async Task KeyboardBrakeInitializationReplaysWhileMovingAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(KeyboardBrakeInitializationReplaysWhileMovingAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            Train train = simulator.PlayerLocomotive.Train;
            BrakeSystem brake = simulator.PlayerLocomotive.BrakeSystem;
            typeof(Train).GetProperty(nameof(Train.SpeedMpS)).SetValue(train, 5f);
            double clock = simulator.ClockTime;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-initialize-");
            string path = Path.Combine(directory.FullName, "initialize-brakes" + FileNameExtensions.ReplayFile);
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "initialize-brakes");
            Guid marker = Guid.NewGuid();
            CommandJournalRecording recording = null;
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                brake.AngleCockAOpen = true;
                brake.BrakeLine1PressurePSI = 0;
                recording = await simulator.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(simulator), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.ControlInitializeBrakes, KeyEventType.KeyPressed);
                Assert.IsFalse(brake.AngleCockAOpen);
                float initializedPressure = brake.BrakeLine1PressurePSI;
                Assert.IsGreaterThan(0f, initializedPressure);
                Assert.IsTrue(simulator.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                await simulator.Log.CaptureReplaySave(path, clock).PublishAsync(token).ConfigureAwait(false);

                brake.AngleCockAOpen = true;
                brake.BrakeLine1PressurePSI = 0;
                await simulator.Log.LoadReplayHistoryAsync(path, clock, token).ConfigureAwait(false);
                Assert.IsTrue(brake.AngleCockAOpen);
                Assert.AreEqual(0f, brake.BrakeLine1PressurePSI);
                simulator.Log.PrepareManualReplay(0);
                Assert.IsInstanceOfType<ReplayEntry<BrakeInitializationRequest>>(simulator.PendingReplayEntries[0]);
                simulator.Log.BeginReplay(false, 0);
                simulator.Update(0);
                Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status);
                Assert.AreEqual(5f, train.SpeedMpS);
                Assert.IsFalse(brake.AngleCockAOpen);
                Assert.AreEqual(initializedPressure, brake.BrakeLine1PressurePSI);

                Simulation journalReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(simulator, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(journalReplay, token).ConfigureAwait(false);
                Assert.AreEqual(5f, journalReplay.PlayerLocomotive.Train.SpeedMpS);
                Assert.IsFalse(journalReplay.PlayerLocomotive.BrakeSystem.AngleCockAOpen);
                Assert.AreEqual(initializedPressure, journalReplay.PlayerLocomotive.BrakeSystem.BrakeLine1PressurePSI);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                locomotiveViewer.UnregisterUserCommandHandling();
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("Air_single_pipe")]
        [DataRow("Vacuum_single_pipe")]
        [DataRow("Manual_braking")]
        public async Task TrainBrakeEquipmentReplaysFromOriginAndCheckpointAsync(string brakeType)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(TrainBrakeEquipmentReplaysFromOriginAndCheckpointAsync), [brakeType], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));
            string stockDirectory = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine");
            await File.WriteAllTextAsync(Path.Combine(stockDirectory, "BrakeCar.wag"), $$"""
                SIMISA@@@@@@@@@@JINX0D0t______
                Wagon ( BrakeCar
                    Type ( Freight )
                    Size ( 3m 4m 8m )
                    Mass ( 20t )
                    WheelRadius ( 0.5m )
                    NumWheels ( 4 )
                    BrakeSystemType ( {{brakeType}} )
                    BrakeEquipmentType ( "Triple_valve, Auxilary_reservoir, Handbrake, Retainer_4_position" )
                    MaxBrakeForce ( 20kN )
                    MaxHandbrakeForce ( 10kN )
                )
                """, token).ConfigureAwait(false);
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", "EngineData ( BridgeEngine BridgeEngine ) )\nWagon ( UiD ( 1 ) WagonData ( BrakeCar BridgeEngine ) )", StringComparison.Ordinal), token).ConfigureAwait(false);
            Simulation setup = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            ProfileUserSettingsModel settings = setup.UserSettings with { SimplifiedControls = false };
            Simulation simulator = await Simulation.CreateAsync(settings, setup.RouteModel, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            Train train = simulator.PlayerLocomotive.Train;
            Assert.HasCount(2, train.Cars);
            BrakeSystem brake = train.Cars[1].BrakeSystem;
            if (brakeType == "Vacuum_single_pipe")
                Assert.IsInstanceOfType<VacuumSinglePipe>(brake);
            if (brakeType == "Manual_braking")
            {
                Assert.IsInstanceOfType<ManualBraking>(brake);
                // Old manual snapshots lacked pipe state and left the loaded car's values unchanged.
                brake.AngleCockAOpen = true;
                brake.AngleCockBOpen = true;
                brake.BrakeLine1PressurePSI = 42;
                await brake.Restore(new BrakeSystemSaveState()).ConfigureAwait(false);
                Assert.IsTrue(brake.AngleCockAOpen);
                Assert.IsTrue(brake.AngleCockBOpen);
                Assert.AreEqual(42f, brake.BrakeLine1PressurePSI);
            }
            BrakeSystemSaveState initial = await brake.Snapshot().ConfigureAwait(false);
            TrainBrakeSaveState initialTrain = await train.BrakeSystem.Snapshot().ConfigureAwait(false);
            double origin = simulator.ClockTime;
            CommandLog log = simulator.Log;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-equipment-");
            string pathA = Path.Combine(directory.FullName, "equipment-A" + FileNameExtensions.ReplayFile);
            string pathB = Path.Combine(directory.FullName, "equipment-B" + FileNameExtensions.ReplayFile);
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "equipment");
            Guid marker = Guid.NewGuid();
            Guid resetMarker = Guid.NewGuid();
            CommandJournalRecording recording = null;
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                recording = await log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(simulator), token).ConfigureAwait(false);
                Key(UserCommand.ControlHandbrakeFull);
                Key(UserCommand.ControlRetainersOn);
                Key(UserCommand.ControlBrakeHoseDisconnect);
                AssertEquipment(100, 25, false);
                Assert.IsTrue(log.CaptureJournalSaveMarker(marker));
                BrakeSystemSaveState saved = await brake.Snapshot().ConfigureAwait(false);
                byte[] snapshot = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
                await log.CaptureReplaySave(pathA, origin).PublishAsync(token).ConfigureAwait(false);

                double finish = origin + 1;
                simulator.Update(finish - origin);
                Key(UserCommand.ControlRetainersOn);
                AssertEquipment(100, 50, false);
                Key(UserCommand.ControlBrakeHoseConnect);
                Key(UserCommand.ControlHandbrakeNone);
                AssertEquipment(0, 50, true);
                double end = finish + 1;
                simulator.Update(end - finish);
                Key(UserCommand.ControlRetainersOff);
                await AssertResetAsync().ConfigureAwait(false);
                Assert.IsTrue(log.CaptureJournalSaveMarker(resetMarker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                await log.CaptureReplaySave(pathB, end).PublishAsync(token).ConfigureAwait(false);

                await brake.Restore(initial).ConfigureAwait(false);
                await train.BrakeSystem.Restore(initialTrain).ConfigureAwait(false);
                simulator.ClockTime = origin;
                await log.LoadReplayHistoryAsync(pathB, end, token).ConfigureAwait(false);
                log.PrepareManualReplay(0);
                Assert.AreEqual(TrainBrakeEquipmentAction.ApplyHandbrakes, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeEquipmentRequest>>(simulator.PendingReplayEntries[0]).Payload.Action);
                log.BeginReplay(false, 0);
                simulator.Update(0);
                AssertEquipment(100, 25, false);
                simulator.Update(finish - origin);
                AssertEquipment(0, 50, true);
                simulator.Update(end - finish);
                Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                await AssertResetAsync().ConfigureAwait(false);

                Simulation restored = await Simulation.CreateAsync(settings, setup.RouteModel, token).ConfigureAwait(false);
                restored.BeforeRestore(simulator.PathName, simulator.InitialLocation);
                await restored.Restore(MemoryPackSerializer.Deserialize<SimulatorSaveState>(snapshot)).ConfigureAwait(false);
                train = restored.OriginalPlayerTrain;
                restored.PlayerLocomotive = (Orts.Simulation.RollingStocks.MSTSLocomotive)train.Cars[0];
                restored.GamePaused = false;
                brake = train.Cars[1].BrakeSystem;
                AssertEquipment(100, 25, false);
                Assert.AreEqual(saved.AngleCockAOpen, brake.AngleCockAOpen);
                Assert.AreEqual(saved.AngleCockBOpen, brake.AngleCockBOpen);
                Assert.AreEqual(saved.BrakeLine1Pressure, brake.BrakeLine1PressurePSI);
                if (brakeType == "Air_single_pipe")
                {
                    Assert.IsGreaterThan(0f, saved.RetainerPressureThreshold);
                    Assert.AreEqual(saved.RetainerPressureThreshold, (await brake.Snapshot().ConfigureAwait(false)).RetainerPressureThreshold);
                }
                CommandLog restoredLog = restored.Log;
                await restoredLog.LoadReplayHistoryAsync(pathB, end, token).ConfigureAwait(false);
                int checkpoint = restoredLog.FindReplayCheckpoint(marker => marker.FileStem == "equipment-A");
                Assert.IsGreaterThanOrEqualTo(0, checkpoint);
                restoredLog.PrepareManualReplay(checkpoint + 1);
                Assert.HasCount(5, restored.PendingReplayEntries);
                restoredLog.BeginReplay(false, 0);
                restored.Update(finish - origin);
                AssertEquipment(0, 50, true);
                restored.Update(end - finish);
                Assert.AreEqual(ReplayPlaybackState.Complete, restoredLog.Status);
                await AssertResetAsync().ConfigureAwait(false);

                await ReplayEquipmentToMarkerAsync(marker).ConfigureAwait(false);
                AssertEquipment(100, 25, false);
                await ReplayEquipmentToMarkerAsync(resetMarker).ConfigureAwait(false);
                Assert.AreEqual(0f, brake.HandbrakePercent);
                Assert.IsTrue(brake.FrontBrakeHoseConnected);
                await AssertResetAsync().ConfigureAwait(false);

                async Task ReplayEquipmentToMarkerAsync(Guid checkpointId)
                {
                    Simulation journalReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], checkpointId,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(simulator, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(journalReplay, token).ConfigureAwait(false);
                    train = journalReplay.PlayerLocomotive.Train;
                    brake = train.Cars[1].BrakeSystem;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                locomotiveViewer.UnregisterUserCommandHandling();
                File.Delete(pathA);
                File.Delete(pathB);
                File.Delete(pair.JournalPath);
                File.Delete(pair.BaselinePath);
                directory.Delete();
            }

            void Key(UserCommand command) => TriggerKey(viewer, command, KeyEventType.KeyPressed);

            async Task AssertResetAsync()
            {
                Assert.AreEqual(RetainerSetting.Exhaust, train.BrakeSystem.RetainerSetting);
                Assert.AreEqual(100, train.BrakeSystem.RetainerPercent);
                if (brakeType == "Air_single_pipe")
                    Assert.AreEqual(0f, (await brake.Snapshot().ConfigureAwait(false)).RetainerPressureThreshold);
            }

            void AssertEquipment(float handbrake, int retainers, bool connected)
            {
                Assert.AreEqual(handbrake, brake.HandbrakePercent);
                Assert.AreEqual(retainers, train.BrakeSystem.RetainerPercent);
                Assert.AreEqual(RetainerSetting.LowPressure, train.BrakeSystem.RetainerSetting);
                Assert.AreEqual(connected, brake.FrontBrakeHoseConnected);
            }
        }
    }
}