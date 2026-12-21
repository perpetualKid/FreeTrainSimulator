using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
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
        public async Task StandaloneResumePreservesDisconnectedLocalThrottleAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(StandaloneResumePreservesDisconnectedLocalThrottleAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mu-save-");
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                MSTSLocomotive lead = live.PlayerLocomotive;
                live.Log.SetCarOperation(lead, CarOperation.MultipleUnitConnection, false);
                lead.SetThrottlePercentWithSound(30);
                live.Update(0.125);
                Assert.AreEqual(30f, lead.LocalThrottlePercent, 0.001f);
                Assert.AreEqual(0f, lead.Train.MUThrottlePercent);

                string path = Path.Combine(directory.FullName, "disconnected" + FileNameExtensions.SaveFile);
                GameSaveState snapshot = new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = StartupSelections(live),
                        Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(lead.Train), PlayerLocomotiveIndex = lead.Train.Cars.IndexOf(lead) },
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                    },
                };
                await GameSaveFile.PublishNewAsync(path, snapshot, token).ConfigureAwait(false);
                GameSaveState saved = await GameSaveFile.ReadAsync(path, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.Payload.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                Assert.AreEqual(RemoteControlGroup.Unconnected, resumed.PlayerLocomotive.RemoteControlGroup);
                Assert.AreEqual(lead.LocalThrottlePercent, resumed.PlayerLocomotive.LocalThrottlePercent);
                Assert.AreEqual(lead.ThrottlePercent, resumed.PlayerLocomotive.ThrottlePercent);
                Assert.AreEqual(lead.Train.MUThrottlePercent, resumed.PlayerLocomotive.Train.MUThrottlePercent);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ExploreJournalReplaysSingleDieselMuConnectionAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysSingleDieselMuConnectionAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mu-journal-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) underLocalThrottle = RetainedPair(directory.FullName, "0003");
            (string JournalPath, string BaselinePath) afterReconnect = RetainedPair(directory.FullName, "0004");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content")).ConfigureAwait(false);
                MSTSLocomotive lead = live.PlayerLocomotive;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Guid connected = CaptureMarker();
                live.Log.SetCarOperation(lead, CarOperation.MultipleUnitConnection, false);
                Assert.AreEqual(RemoteControlGroup.Unconnected, lead.RemoteControlGroup);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid disconnected = CaptureMarker();
                lead.SetThrottlePercentWithSound(30);
                live.Update(0.125);
                Assert.AreEqual(30f, lead.LocalThrottlePercent, 0.001f);
                Assert.AreEqual(0f, lead.Train.MUThrottlePercent);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, underLocalThrottle.JournalPath, underLocalThrottle.BaselinePath, token).ConfigureAwait(false);
                Guid local = CaptureMarker();
                live.Log.SetCarOperation(lead, CarOperation.MultipleUnitConnection, true);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, afterReconnect.JournalPath, afterReconnect.BaselinePath, token).ConfigureAwait(false);
                Guid reconnected = CaptureMarker();
                live.Update(0.125);
                Guid transmitted = CaptureMarker();
                Assert.AreEqual(30f, lead.Train.MUThrottlePercent, 0.001f);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                await AssertMarkerAsync(1, connected, RemoteControlGroup.FrontGroupSync, 0, 0).ConfigureAwait(false);
                for (int segment = 1; segment <= 2; segment++)
                {
                    await AssertMarkerAsync(segment, disconnected, RemoteControlGroup.Unconnected, 0, 0).ConfigureAwait(false);
                    await AssertMarkerAsync(segment, local, RemoteControlGroup.Unconnected, 30, 0).ConfigureAwait(false);
                    await AssertMarkerAsync(segment, reconnected, RemoteControlGroup.FrontGroupSync, 30, 0).ConfigureAwait(false);
                    await AssertMarkerAsync(segment, transmitted, RemoteControlGroup.FrontGroupSync, 30, 30).ConfigureAwait(false);
                }
                await AssertMarkerAsync(3, local, RemoteControlGroup.Unconnected, 30, 0).ConfigureAwait(false);
                await AssertMarkerAsync(4, reconnected, RemoteControlGroup.FrontGroupSync, 30, 0).ConfigureAwait(false);
                await AssertMarkerAsync(4, transmitted, RemoteControlGroup.FrontGroupSync, 30, 30).ConfigureAwait(false);

                Guid CaptureMarker()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task AssertMarkerAsync(int segment, Guid marker, RemoteControlGroup group, float localThrottle, float trainThrottle)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair, successor, underLocalThrottle, afterReconnect], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(group, replay.PlayerLocomotive.RemoteControlGroup);
                    Assert.AreEqual(localThrottle, replay.PlayerLocomotive.LocalThrottlePercent, 0.001f);
                    Assert.AreEqual(trainThrottle, replay.PlayerLocomotive.Train.MUThrottlePercent, 0.001f);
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
        public async Task ExploreJournalReplaysPerCarAirBrakeOperationsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalReplaysPerCarAirBrakeOperationsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-car-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateDistributedPowerExploreAsync(directory.FullName, token).ConfigureAwait(false);
                Assert.IsTrue(live.UserSettings.SimplifiedControls);
                MSTSWagon rear = (MSTSWagon)live.PlayerLocomotive.Train.Cars[1];
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.SetCarOperation(rear, CarOperation.Handbrake, true);
                live.Log.SetCarOperation(rear, CarOperation.FrontBrakeHose, false);
                live.Log.SetCarOperation(rear, CarOperation.FrontAngleCock, false);
                live.Log.SetCarOperation(rear, CarOperation.RearAngleCock, false);
                live.Log.SetCarOperation(rear, CarOperation.BleedOffValve, true);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid checkpoint = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(checkpoint));
                float checkpointCylinderPressure = rear.BrakeSystem.GetCylPressurePSI();
                live.Update(0.125);
                Guid applied = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(applied));
                Assert.AreEqual((100f, false, false, false, true), BrakeEquipment(rear));
                (float Handbrake, bool Hose, bool FrontCock, bool RearCock, bool BleedValve) leadApplied = BrakeEquipment(live.PlayerLocomotive);
                float appliedPressure = rear.BrakeSystem.BrakeLine1PressurePSI;
                float appliedCylinderPressure = rear.BrakeSystem.GetCylPressurePSI();

                live.Log.SetCarOperation(rear, CarOperation.BleedOffValve, false);
                Guid closed = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(closed));
                Assert.AreEqual((100f, false, false, false, false), BrakeEquipment(rear));
                live.Update(0.125);
                Guid advanced = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(advanced));
                float advancedPressure = rear.BrakeSystem.BrakeLine1PressurePSI;
                Assert.IsLessThan(appliedPressure - 0.001f, advancedPressure, "The isolated pipe must supply air to the depleted reservoir.");
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    Simulation checkpointReplay = await ReplayAsync(checkpoint, segment).ConfigureAwait(false);
                    Assert.AreEqual(checkpointCylinderPressure, checkpointReplay.PlayerLocomotive.Train.Cars[1].BrakeSystem.GetCylPressurePSI());
                    Simulation appliedReplay = await ReplayAsync(applied, segment).ConfigureAwait(false);
                    Assert.AreEqual((100f, false, false, false, true), BrakeEquipment((MSTSWagon)appliedReplay.PlayerLocomotive.Train.Cars[1]));
                    Assert.AreEqual(leadApplied, BrakeEquipment(appliedReplay.PlayerLocomotive));
                    Assert.AreEqual(appliedPressure, appliedReplay.PlayerLocomotive.Train.Cars[1].BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                    Assert.AreEqual(appliedCylinderPressure, appliedReplay.PlayerLocomotive.Train.Cars[1].BrakeSystem.GetCylPressurePSI(), 0.001f);

                    Simulation closedReplay = await ReplayAsync(closed, segment).ConfigureAwait(false);
                    Assert.AreEqual((100f, false, false, false, false), BrakeEquipment((MSTSWagon)closedReplay.PlayerLocomotive.Train.Cars[1]));

                    Simulation advancedReplay = await ReplayAsync(advanced, segment).ConfigureAwait(false);
                    Assert.AreEqual(advancedPressure, advancedReplay.PlayerLocomotive.Train.Cars[1].BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                }

                Simulation mismatched = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], applied, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                MSTSWagon changedRear = (MSTSWagon)mismatched.PlayerLocomotive.Train.Cars[1];
                mismatched.PlayerLocomotive.Train.Cars.Reverse();
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, token)).ConfigureAwait(false);
                Assert.AreEqual(0f, changedRear.BrakeSystem.HandbrakePercent);

                async Task<Simulation> ReplayAsync(Guid marker, int segment)
                {
                    CarManager.LoadedCars.Remove(rear.WagFilePath);
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    return playback;
                }

                static (float Handbrake, bool Hose, bool FrontCock, bool RearCock, bool BleedValve) BrakeEquipment(MSTSWagon car) =>
                    (car.BrakeSystem.HandbrakePercent, car.BrakeSystem.FrontBrakeHoseConnected, car.BrakeSystem.AngleCockAOpen,
                        car.BrakeSystem.AngleCockBOpen, car.BrakeSystem.BleedOffValveOpen);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false, CarOperation.MainPower)]
        [DataRow(false, CarOperation.MultipleUnitConnection)]
        [DataRow(true, CarOperation.Handbrake)]
        public async Task ExcludedPerCarOperationsApplyLiveWithoutStoppingJournalAsync(bool convertedBrakes, CarOperation operation)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExcludedPerCarOperationsApplyLiveWithoutStoppingJournalAsync), [convertedBrakes, operation], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-car-journal-excluded-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateDistributedPowerExploreAsync(directory.FullName, string.Empty, convertedBrakes, token).ConfigureAwait(false);
                MSTSDieselLocomotive rear = (MSTSDieselLocomotive)live.PlayerLocomotive.Train.Cars[1];
                if (convertedBrakes)
                {
                    Assert.AreEqual(live.PlayerLocomotive.BrakeSystemType, rear.BrakeSystemType);
                    InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.StartRecoverableCommandJournalRecordingAsync(
                        pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token)).ConfigureAwait(false);
                    Assert.Contains("brake system converted by Simplified Controls", error.Message);
                    Assert.IsFalse(File.Exists(pair.JournalPath));
                    Assert.IsFalse(File.Exists(pair.BaselinePath));
                    live.Log.SetCarOperation(rear, CarOperation.Handbrake, true);
                    Assert.AreEqual(100f, rear.BrakeSystem.HandbrakePercent);
                    string savePath = Path.Combine(directory.FullName, "converted" + FileNameExtensions.SaveFile);
                    GameSaveState snapshot = new GameSaveState
                    {
                        Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation },
                        Payload = new GameSavePayload
                        {
                            ProfileSelections = StartupSelections(live),
                            Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain), PlayerLocomotiveIndex = 0 },
                            Simulator = await live.Snapshot().ConfigureAwait(false),
                        },
                    };
                    await GameSaveFile.PublishNewAsync(savePath, snapshot, token).ConfigureAwait(false);
                    GameSaveState saved = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                    CarManager.LoadedCars.Remove(rear.WagFilePath);
                    Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.Payload.ProfileSelections, token).ConfigureAwait(false);
                    resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                    await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                    resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                    Assert.AreNotEqual(resumed.PlayerLocomotive.BrakeSystemType, ((MSTSWagon)resumed.PlayerLocomotive.Train.Cars[1]).BrakeSystemType);
                    InvalidOperationException resumedError = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => resumed.Log.StartRecoverableCommandJournalRecordingAsync(
                        pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), saved.Payload.ProfileSelections, token)).ConfigureAwait(false);
                    Assert.Contains("brake system converted by Simplified Controls", resumedError.Message);
                    Assert.IsFalse(File.Exists(pair.JournalPath));
                    Assert.IsFalse(File.Exists(pair.BaselinePath));
                    return;
                }
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.SetCarOperation(rear, operation, false);
                if (operation == CarOperation.MainPower)
                    Assert.IsTrue(rear.DieselEngines[0].State is DieselEngineState.Stopping or DieselEngineState.Stopped);
                else
                    Assert.AreEqual(RemoteControlGroup.Unconnected, rear.RemoteControlGroup);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                CommandJournalDrainResult result = await recording.StopAsync().ConfigureAwait(false);
                recording = null;
                Assert.IsTrue(result.CompletedCleanly);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("Switch")]
        [DataRow("PushButtons")]
        public async Task CarOperationsReplayOnlyOnTheRecordedVehicleAsync(string batteryMode)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CarOperationsReplayOnlyOnTheRecordedVehicleAsync), [batteryMode], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-car-replay-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "car" + FileNameExtensions.ReplayFile);
                string batteryDefinition = $"ORTSBattery ( Mode ( {batteryMode} ) Delay ( 0s ) )";
                Simulation simulator = await CreateDistributedPowerExploreAsync(directory.FullName, batteryDefinition, token).ConfigureAwait(false);
                MSTSLocomotive lead = simulator.PlayerLocomotive;
                MSTSLocomotive remote = (MSTSLocomotive)lead.Train.Cars[1];
                CommandLog log = simulator.Log;
                Assert.AreEqual(DieselEngineState.Running, ((MSTSDieselLocomotive)remote).DieselEngines[0].State);
                bool handbrake = remote.BrakeSystem.HandbrakePercent == 0;
                bool hose = !remote.BrakeSystem.FrontBrakeHoseConnected;
                bool frontCock = !remote.BrakeSystem.AngleCockAOpen;
                bool rearCock = !remote.BrakeSystem.AngleCockBOpen;
                bool bleedValve = !remote.BrakeSystem.BleedOffValveOpen;
                bool etsCable = !remote.PowerSupply.FrontElectricTrainSupplyCableConnected;
                bool battery = !remote.PowerSupply.BatterySwitch.On;
                (CarOperation Operation, bool Enabled)[] requests =
                [
                    (CarOperation.MainPower, false), (CarOperation.Handbrake, handbrake), (CarOperation.FrontBrakeHose, hose),
                    (CarOperation.FrontAngleCock, frontCock), (CarOperation.RearAngleCock, rearCock), (CarOperation.BleedOffValve, bleedValve),
                    (CarOperation.FrontElectricTrainSupplyCable, etsCable), (CarOperation.Battery, battery), (CarOperation.MultipleUnitConnection, false),
                ];
                double clock = simulator.ClockTime;
                foreach ((CarOperation operation, bool enabled) in requests)
                    log.SetCarOperation(remote, operation, enabled);
                AssertRemoteState(remote);
                Assert.AreEqual(DieselEngineState.Running, ((MSTSDieselLocomotive)lead).DieselEngines[0].State);
                bool leadCock = lead.BrakeSystem.AngleCockAOpen;
                Assert.AreEqual(RemoteControlGroup.FrontGroupSync, lead.RemoteControlGroup);
                await log.CaptureReplaySave(path, clock).PublishAsync(token).ConfigureAwait(false);

                Simulation playback = await CreateDistributedPowerExploreAsync(directory.FullName, batteryDefinition, token).ConfigureAwait(false);
                MSTSLocomotive replayLead = playback.PlayerLocomotive;
                MSTSLocomotive replayRemote = (MSTSLocomotive)replayLead.Train.Cars[1];
                CommandLog playbackLog = playback.Log;
                await playbackLog.LoadReplayHistoryAsync(path, clock, token).ConfigureAwait(false);
                ReplayEntry<CarOperationRequest>[] entries = playbackLog.ReplayHistory.OfType<ReplayEntry<CarOperationRequest>>().ToArray();
                Assert.AreSequenceEqual(requests, entries.Select(entry => (entry.Payload.Operation, entry.Payload.Enabled.Value)).ToArray());
                Assert.IsTrue(entries.All(entry => entry.Payload.CarIndex == 1 && entry.Payload.CarId == replayRemote.CarID));
                Assert.AreEqual(-1, playbackLog.FindReplayCheckpoint(_ => true));
                Assert.ThrowsExactly<InvalidDataException>(() => playbackLog.PrepareManualReplay(1));
                playbackLog.PrepareManualReplay(0);
                playbackLog.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Complete, playback.Update(0).Status);
                AssertRemoteState(replayRemote);
                Assert.AreEqual(DieselEngineState.Running, ((MSTSDieselLocomotive)replayLead).DieselEngines[0].State);
                Assert.AreEqual(leadCock, replayLead.BrakeSystem.AngleCockAOpen);
                Assert.AreEqual(RemoteControlGroup.FrontGroupSync, replayLead.RemoteControlGroup);

                await playbackLog.LoadReplayHistoryAsync(path, clock, token).ConfigureAwait(false);
                playbackLog.NoteSnapshotResume();
                Assert.ThrowsExactly<NotSupportedException>(() => playbackLog.CaptureReplaySave(path, clock));

                await playbackLog.LoadReplayHistoryAsync(path, clock, token).ConfigureAwait(false);
                playbackLog.PrepareManualReplay(0);
                playbackLog.BeginReplay(false, 0);
                replayLead.Train.Cars.Reverse();
                Assert.ThrowsExactly<InvalidDataException>(() => playback.Update(0));
                Assert.AreEqual(leadCock, replayLead.BrakeSystem.AngleCockAOpen);

                void AssertRemoteState(MSTSLocomotive car)
                {
                    Assert.IsTrue(((MSTSDieselLocomotive)car).DieselEngines[0].State is DieselEngineState.Stopping or DieselEngineState.Stopped);
                    Assert.AreEqual(handbrake ? 100f : 0f, car.BrakeSystem.HandbrakePercent);
                    Assert.AreEqual(hose, car.BrakeSystem.FrontBrakeHoseConnected);
                    Assert.AreEqual(frontCock, car.BrakeSystem.AngleCockAOpen);
                    Assert.AreEqual(rearCock, car.BrakeSystem.AngleCockBOpen);
                    Assert.AreEqual(bleedValve, car.BrakeSystem.BleedOffValveOpen);
                    Assert.AreEqual(etsCable, car.PowerSupply.FrontElectricTrainSupplyCableConnected);
                    if (batteryMode == "Switch")
                        Assert.AreEqual(battery, car.PowerSupply.BatterySwitch.CommandSwitch);
                    Assert.IsFalse(car.PowerSupply.BatterySwitch.CommandButtonOn);
                    Assert.IsFalse(car.PowerSupply.BatterySwitch.CommandButtonOff);
                    Assert.AreEqual(RemoteControlGroup.Unconnected, car.RemoteControlGroup);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}