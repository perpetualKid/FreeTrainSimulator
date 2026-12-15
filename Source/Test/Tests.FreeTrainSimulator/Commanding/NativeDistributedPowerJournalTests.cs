using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.State;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task DistributedPowerJournalReplaysRemoteTractionFromOriginAndHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DistributedPowerJournalReplaysRemoteTractionFromOriginAndHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateDirectory(Path.Combine("TestResults", "dp-journal-" + Guid.NewGuid().ToString("N")));
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "0003");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartDistributedPowerJournalExploreAsync(directory.FullName, token).ConfigureAwait(false);
                Train train = live.OriginalPlayerTrain;
                MSTSDieselLocomotive lead = (MSTSDieselLocomotive)live.PlayerLocomotive;
                MSTSDieselLocomotive remote = (MSTSDieselLocomotive)train.Cars[2];
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.0625);
                int idleNotch = lead.DistributedPowerDynamicBrakeController.NotchIndex;
                lead.DistributedPowerDynamicBrakeController.NotchIndex = idleNotch + 1;
                await RefuseHandoffAsync().ConfigureAwait(false);
                lead.DistributedPowerDynamicBrakeController.NotchIndex = idleNotch;

                float[] atHandoff = CaptureDistributedPower(live);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.ChangeDistributedPower(DistributedPowerAction.MoveToBack);
                Assert.AreEqual(RemoteControlGroup.RearGroupAsync, remote.RemoteControlGroup);
                await RefuseHandoffAsync().ConfigureAwait(false);
                live.Log.ChangeDistributedPower(DistributedPowerAction.Traction);
                float firstStep = remote.ThrottlePercent;
                Assert.IsGreaterThan(0, firstStep);
                live.Log.ChangeDistributedPower(DistributedPowerAction.Increase);
                Assert.IsGreaterThan(firstStep, remote.ThrottlePercent);
                await RefuseHandoffAsync().ConfigureAwait(false);
                live.Update(0.125);
                Guid firstUpdate = Mark();
                float[] afterFirstUpdate = CaptureDistributedPower(live);
                live.Update(0);
                live.Update(0.0625);
                Assert.AreEqual(0, lead.ThrottlePercent);
                Assert.IsGreaterThan(0, remote.MotiveForceN);
                Assert.IsGreaterThan(remote.DieselEngines[0].IdleRPM, remote.DieselEngines[0].RealRPM);
                Guid traction = Mark();
                float[] underTraction = CaptureDistributedPower(live);

                live.Log.ChangeDistributedPower(DistributedPowerAction.Decrease);
                Assert.AreEqual(firstStep, remote.ThrottlePercent, 0.001f);
                live.Update(0.03125);
                Guid decreased = Mark();
                float[] afterDecrease = CaptureDistributedPower(live);
                live.Log.ChangeDistributedPower(DistributedPowerAction.Idle);
                Assert.AreEqual(0, remote.ThrottlePercent);
                live.Log.ChangeDistributedPower(DistributedPowerAction.MoveToFront);
                Assert.AreEqual(RemoteControlGroup.FrontGroupSync, remote.RemoteControlGroup);
                live.Update(0.125);
                Guid idle = Mark();
                float[] afterIdle = CaptureDistributedPower(live);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach ((Guid marker, float[] expected) in new[] { (firstUpdate, afterFirstUpdate), (traction, underTraction), (decreased, afterDecrease), (idle, afterIdle) })
                {
                    for (int segment = 1; segment <= 2; segment++)
                    {
                        Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                            (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                        if (segment == 2)
                            Assert.AreSequenceEqual(atHandoff, CaptureDistributedPower(replay), "Remote state immediately after retained restore");
                        CommandJournalRecovery.AdvanceToMarker(replay, token);
                        Assert.AreSequenceEqual(expected, CaptureDistributedPower(replay), $"Playback from segment {segment} to marker {marker}");
                    }
                }

                Simulation mismatch = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], firstUpdate, null, 2,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                TrainCar separator = mismatch.OriginalPlayerTrain.Cars[1];
                TrainCarSaveState changedSeparator = await separator.Snapshot().ConfigureAwait(false);
                changedSeparator.Flipped = !changedSeparator.Flipped;
                await separator.Restore(changedSeparator).ConfigureAwait(false);
                InvalidDataException wrongFingerprint = Assert.ThrowsExactly<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarker(mismatch, token));
                Assert.Contains("recorded player consist and lead locomotive", wrongFingerprint.Message);
                Assert.AreEqual(RemoteControlGroup.FrontGroupSync, mismatch.OriginalPlayerTrain.Cars[2].RemoteControlGroup);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task RefuseHandoffAsync()
                {
                    InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                        recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                    Assert.Contains("distributed-power journal baseline", error.Message);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.IsFalse(File.Exists(refused.JournalPath));
                    Assert.IsFalse(File.Exists(refused.BaselinePath));
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task DistributedPowerJournalRefusesIdleHandoffWithPendingRpmMotionAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DistributedPowerJournalRefusesIdleHandoffWithPendingRpmMotionAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateDirectory(Path.Combine("TestResults", "dp-rpm-" + Guid.NewGuid().ToString("N")));
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartDistributedPowerJournalExploreAsync(directory.FullName, token).ConfigureAwait(false);
                Train train = live.OriginalPlayerTrain;
                MSTSDieselLocomotive remote = (MSTSDieselLocomotive)train.Cars[2];
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                for (int step = 0; step < 16 && !remote.LocomotivePowerSupply.MainPowerSupplyOn; step++)
                    live.Update(0.0625);
                Assert.IsTrue(remote.LocomotivePowerSupply.MainPowerSupplyOn);
                live.Log.ChangeDistributedPower(DistributedPowerAction.MoveToBack);
                live.Log.ChangeDistributedPower(DistributedPowerAction.Traction);
                // A zero-duration native step computes the acceleration without advancing RPM or position.
                live.Update(0);
                live.Log.ChangeDistributedPower(DistributedPowerAction.Idle);
                live.Log.ChangeDistributedPower(DistributedPowerAction.MoveToFront);
                live.Update(0);
                Assert.AreEqual(RemoteControlGroup.FrontGroupSync, remote.RemoteControlGroup);
                Assert.AreEqual(0, train.SpeedMpS);
                Assert.AreEqual(0, remote.ThrottlePercent);
                Assert.AreEqual(0, remote.MotiveForceN);
                Assert.AreEqual(remote.DieselEngines[0].IdleRPM, remote.DieselEngines[0].RealRPM);
                Assert.IsGreaterThan(0, remote.DieselEngines[0].EngineRPMchangeRPMpS);
                InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.Contains("distributed-power journal baseline", error.Message);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.JournalPath));
                Assert.IsFalse(File.Exists(refused.BaselinePath));

                live.Update(0.0625);
                Assert.IsGreaterThan(remote.DieselEngines[0].IdleRPM, remote.DieselEngines[0].RealRPM);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task DistributedPowerDeclinedForCoastingOriginOrPoweredSeparatorAsync(bool poweredSeparator)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DistributedPowerDeclinedForCoastingOriginOrPoweredSeparatorAsync), [poweredSeparator], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateDirectory(Path.Combine("TestResults", "dp-generic-" + Guid.NewGuid().ToString("N")));
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartDistributedPowerJournalExploreAsync(directory.FullName, poweredSeparator, token).ConfigureAwait(false);
                Train train = live.OriginalPlayerTrain;
                if (!poweredSeparator)
                {
                    live.PlayerLocomotive.SetThrottlePercentWithSound(60);
                    for (int step = 0; step < 32 && train.SpeedMpS == 0; step++)
                        live.Update(0.125);
                    live.PlayerLocomotive.SetThrottleValue(0);
                    live.Update(0.0625);
                    Assert.IsGreaterThan(0, train.SpeedMpS);
                    Assert.AreEqual(0, live.PlayerLocomotive.ThrottlePercent);
                }
                else
                    Assert.IsNotNull(train.Cars[1].PowerSupply);

                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetTrainBrakeValue(0.45f);
                live.Update(0.0625);
                float brake = live.PlayerLocomotive.TrainBrakeController.CurrentValue;
                Assert.IsGreaterThan(0, brake);
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.ChangeDistributedPower(DistributedPowerAction.MoveToBack);
                Assert.AreEqual(RemoteControlGroup.RearGroupAsync, train.Cars[2].RemoteControlGroup);
                Assert.IsTrue(recording.RecordingFailed);
                live.Log.ChangeDistributedPower(DistributedPowerAction.Traction);
                Assert.IsGreaterThan(0, train.Cars[2].ThrottlePercent);
                Assert.IsFalse(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                await recording.StopAsync().ConfigureAwait(false);
                recording = null;

                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root], marker,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                CommandJournalRecovery.AdvanceToMarker(replay, token);
                Assert.AreEqual(brake, replay.PlayerLocomotive.TrainBrakeController.CurrentValue);
                Assert.AreEqual(RemoteControlGroup.FrontGroupSync, replay.OriginalPlayerTrain.Cars[2].RemoteControlGroup);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task DistributedPowerDynamicBrakeRemainsLiveButStopsJournalAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DistributedPowerDynamicBrakeRemainsLiveButStopsJournalAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateDirectory(Path.Combine("TestResults", "dp-unsupported-" + Guid.NewGuid().ToString("N")));
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await StartDistributedPowerJournalExploreAsync(directory.FullName, token).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ChangeDistributedPower(DistributedPowerAction.MoveToBack);
                Assert.IsTrue(recording.RecordingActive);
                live.Log.ChangeDistributedPower(DistributedPowerAction.DynamicBrake);
                Assert.AreEqual(DistributedPowerMode.Brake, live.OriginalPlayerTrain.DistributedPowerMode);
                Assert.IsTrue(recording.RecordingFailed);
                Assert.IsFalse(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        private static float[] CaptureDistributedPower(Simulation simulator)
        {
            Train train = simulator.OriginalPlayerTrain;
            MSTSDieselLocomotive lead = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            MSTSDieselLocomotive remote = (MSTSDieselLocomotive)train.Cars[2];
            PropertyInfo pendingFuel = typeof(MSTSDieselLocomotive).GetProperty("PendingFuelConsumption", BindingFlags.Instance | BindingFlags.NonPublic);
            return [(float)(simulator.ClockTime - TimeSpan.FromHours(12).TotalSeconds), (float)train.DistributedPowerMode,
                (float)remote.RemoteControlGroup, remote.DistributedPowerUnitId, remote.ThrottlePercent,
                lead.DistributedPowerThrottleController.CurrentValue, lead.DistributedPowerThrottleController.IntermediateValue,
                lead.DistributedPowerThrottleController.NotchIndex, lead.DistributedPowerDynamicBrakeController.NotchIndex,
                remote.MotiveForceN, remote.DieselEngines[0].RealRPM, remote.FuelController.CurrentValue, (float)pendingFuel.GetValue(remote),
                remote.LocomotivePowerSupply.MainPowerSupplyOn ? 1 : 0, remote.BrakeSystem.GetCylPressurePSI(), train.SpeedMpS];
        }

        private Task<Simulation> StartDistributedPowerJournalExploreAsync(string contentRoot, CancellationToken token) =>
            StartDistributedPowerJournalExploreAsync(contentRoot, false, token);

        private async Task<Simulation> StartDistributedPowerJournalExploreAsync(string contentRoot, bool poweredSeparator, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            string stock = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine");
            string enginePath = Path.Combine(stock, "BridgeEngine.eng");
            string engine = await File.ReadAllTextAsync(enginePath, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(enginePath, engine.Replace("MaxDieselLevel ( 100l )", """
                MaxDieselLevel ( 100l )
                DieselEngineIdleRPM ( 150 )
                DieselEngineMaxRPM ( 1000 )
                DieselUsedPerHourAtIdle ( 3600l )
                EngineControllers (
                    Throttle ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )
                    Brake_Dynamic ( 0 1 0.1 0 NumNotches ( 3 Notch ( 0 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 1 0 Dummy ) ) )
                    Brake_Train ( 0 1 0.1 0 NumNotches ( 3
                        Notch ( 0 0 TrainBrakesControllerReleaseStart )
                        Notch ( 0.1 1 TrainBrakesControllerApplyStart )
                        Notch ( 1 0 TrainBrakesControllerEmergencyStart )
                    ) )
                )
                """, StringComparison.Ordinal), token).ConfigureAwait(false);
            string powerSupply = poweredSeparator ? "ORTSPowerSupply ( Default )" : string.Empty;
            await File.WriteAllTextAsync(Path.Combine(stock, "Separator.wag"), $$"""
                SIMISA@@@@@@@@@@JINX0D0t______
                Wagon ( Separator
                    Type ( Freight )
                    Size ( 3m 4m 8m )
                    Mass ( 20t )
                    WheelRadius ( 0.5m )
                    NumWheels ( 4 )
                    BrakeSystemType ( Air_single_pipe )
                    BrakeEquipmentType ( "Triple_valve, Auxilary_reservoir, Handbrake" )
                    MaxBrakeForce ( 20kN )
                    {{powerSupply}}
                )
                """, token).ConfigureAwait(false);
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", """
                EngineData ( BridgeEngine BridgeEngine ) )
                Wagon ( UiD ( 1 ) WagonData ( Separator BridgeEngine ) )
                Engine ( UiD ( 2 ) EngineData ( BridgeEngine BridgeEngine ) )
                """, StringComparison.Ordinal), token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            simulator.SetExplore(await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false), fixture.ConsistFile,
                TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            simulator.PlayerLocomotive.SetDirection(MidpointDirection.Forward);
            Train train = simulator.OriginalPlayerTrain;
            Assert.HasCount(3, train.Cars);
            Assert.AreEqual(1, simulator.PlayerLocomotive.DistributedPowerUnitId);
            Assert.AreEqual(2, ((MSTSDieselLocomotive)train.Cars[2]).DistributedPowerUnitId);
            Assert.AreEqual(RemoteControlGroup.FrontGroupSync, train.Cars[2].RemoteControlGroup);
            return simulator;
        }
    }
}