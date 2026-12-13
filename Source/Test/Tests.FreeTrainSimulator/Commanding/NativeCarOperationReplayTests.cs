using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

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