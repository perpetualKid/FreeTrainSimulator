using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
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
        public async Task IdleDiscreteEngineBrakeRecoveryPreservesNextDecreaseAsync(bool branchAtHeldCutoff)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(IdleDiscreteEngineBrakeRecoveryPreservesNextDecreaseAsync),
                [branchAtHeldCutoff], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"engine-brake-boundary-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
            (string JournalPath, string BaselinePath) next = RetainedPair(directory, "next");
            CommandJournalRecording recording = null;
            try
            {
                Simulation origin = await CreateBrakeJournalExploreAsync(false, token).ConfigureAwait(false);
                ScriptedBrakeController brake = origin.PlayerLocomotive.EngineBrakeController;
                brake.SetValue(1);
                recording = await origin.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(origin), token).ConfigureAwait(false);
                origin.PlayerLocomotive.HandleLiveEngineBrakeKey(false, true, () => { });
                origin.Update(0.125);
                Assert.AreEqual(0.5f, brake.CurrentValue);
                Assert.AreEqual(0.9375f, brake.IntermediateValue);

                Simulation live = origin;
                if (branchAtHeldCutoff)
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                    (live, _) = await CommandLog.RecoverCommandJournalAsync([root], 0,
                        (selections, cancellationToken) => InitializeRetainedRecoveryAsync(origin, selections, cancellationToken), token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Cutoff, live.Update(1).Status);
                    Assert.AreEqual(-1f, live.PlayerLocomotive.EngineBrakeController.UpdateValue);
                    recording = await live.Log.BranchRecoveredCommandJournalAsync(next.JournalPath, next.BaselinePath, Guid.NewGuid(), token).ConfigureAwait(false);
                }
                else
                {
                    origin.PlayerLocomotive.HandleLiveEngineBrakeKey(false, false, () => { });
                    recording = await origin.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                }

                brake = live.PlayerLocomotive.EngineBrakeController;
                Assert.AreEqual(0f, brake.UpdateValue);
                Assert.AreEqual(0.9375f, brake.IntermediateValue);
                if (branchAtHeldCutoff)
                {
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                    (Simulation branch, _) = await CommandLog.RecoverCommandJournalAsync([next], 0,
                        (selections, cancellationToken) => InitializeRetainedRecoveryAsync(origin, selections, cancellationToken), token).ConfigureAwait(false);
                    ScriptedBrakeController branchBrake = branch.PlayerLocomotive.EngineBrakeController;
                    Assert.AreEqual(0f, branchBrake.UpdateValue);
                    Assert.AreEqual(0.9375f, branchBrake.IntermediateValue);
                    branch.Log.TakeOverReplay();
                    branchBrake.StartDecrease(null, false);
                    branch.Update(0.125);
                    Assert.AreEqual(0.5f, branchBrake.CurrentValue);
                    Assert.AreEqual(0.875f, branchBrake.IntermediateValue);
                    return;
                }

                live.PlayerLocomotive.HandleLiveEngineBrakeKey(false, true, () => { });
                live.Update(0.125);
                live.PlayerLocomotive.HandleLiveEngineBrakeKey(false, false, () => { });
                live.Update(0.125);
                Assert.AreEqual(0.5f, brake.CurrentValue, "The next decrease must not enter the lower smooth notch yet.");
                Assert.AreEqual(0.875f, brake.IntermediateValue);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([root, next], 0,
                    (selections, cancellationToken) => InitializeRetainedRecoveryAsync(origin, selections, cancellationToken), token).ConfigureAwait(false);
                ScriptedBrakeController recoveredBrake = recovered.PlayerLocomotive.EngineBrakeController;
                Assert.AreEqual(0.9375f, recoveredBrake.IntermediateValue, "Recovery must not normalize the idle handle to its effective notch.");
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Update(1).Status);
                Assert.AreEqual(0.5f, recoveredBrake.CurrentValue);
                Assert.AreEqual(0.875f, recoveredBrake.IntermediateValue);
                Assert.AreEqual(0f, recoveredBrake.UpdateValue);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task SubThresholdEngineBrakeCabInputReplaysButClampedNoOpDoesNotRecordAsync(bool discrete)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SubThresholdEngineBrakeCabInputReplaysButClampedNoOpDoesNotRecordAsync), [discrete], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"engine-brake-cab-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory, "root");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = discrete ? await CreateBrakeJournalExploreAsync(false, token).ConfigureAwait(false) : await CreateExploreAsync(true).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                ScriptedBrakeController brake = locomotive.EngineBrakeController;
                float initial = discrete ? 0.5f : 0f;
                float requested = initial + 0.05f;
                brake.SetValue(initial);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                locomotive.SetEngineBrakeValue(discrete ? initial : -1);
                Assert.IsTrue(recording.RecordingActive);
                Assert.AreEqual(initial, brake.IntermediateValue);
                Assert.IsEmpty(live.Log.ReplayHistory);
                Guid unchanged = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(unchanged));

                locomotive.SetEngineBrakeValue(requested);
                Assert.AreEqual(requested, brake.IntermediateValue);
                Assert.AreEqual(discrete ? initial : requested, brake.CurrentValue);
                Assert.HasCount(1, live.Log.ReplayHistory);
                BrakeHandleRequest request = Assert.IsInstanceOfType<ReplayEntry<BrakeHandleRequest>>(live.Log.ReplayHistory[0]).Payload;
                Assert.AreEqual(BrakeHandle.Independent, request.Handle);
                Assert.AreEqual(BrakeHandleAction.SetValue, request.Action);
                Assert.AreEqual(requested, request.Value);
                Guid changed = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(changed));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertMarkerAsync(unchanged, initial, initial).ConfigureAwait(false);
                await AssertMarkerAsync(changed, discrete ? initial : requested, requested).ConfigureAwait(false);

                async Task AssertMarkerAsync(Guid marker, float current, float intermediate)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    ScriptedBrakeController restored = replay.PlayerLocomotive.EngineBrakeController;
                    Assert.AreEqual(current, restored.CurrentValue);
                    Assert.AreEqual(intermediate, restored.IntermediateValue);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        private Task<Simulation> CreateBrakeJournalExploreAsync(bool dynamicBrake, CancellationToken token)
            => CreateBrakeJournalExploreAsync(dynamicBrake, false, false, token);

        private Task<Simulation> CreateBrakeJournalExploreAsync(bool dynamicBrake, bool brakemanBrake, bool notchedDynamicBrake, CancellationToken token)
            => CreateBrakeJournalExploreAsync(dynamicBrake, brakemanBrake, notchedDynamicBrake, false, token);

        private Task<Simulation> CreateBrakeJournalExploreAsync(bool dynamicBrake, bool brakemanBrake, bool notchedDynamicBrake, bool addRearEngine, CancellationToken token)
            => CreateBrakeJournalExploreAsync(dynamicBrake, brakemanBrake, notchedDynamicBrake, addRearEngine, string.Empty, string.Empty, token);

        private async Task<Simulation> CreateBrakeJournalExploreAsync(bool dynamicBrake, bool brakemanBrake, bool notchedDynamicBrake, bool addRearEngine,
            string additionalEngineParameters, string additionalControllers, CancellationToken token)
        {
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));
            string enginePath = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
            string engine = await File.ReadAllTextAsync(enginePath, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(enginePath, engine.Replace("MaxDieselLevel ( 100l )", """
                MaxDieselLevel ( 100l )
                DieselEngineIdleRPM ( 150 )
                DieselEngineMaxRPM ( 1000 )
                DieselEngineMaxRPMChangeRate ( 100 )
                TrainBrakesControllerMaxSystemPressure ( 90psi )
                TrainBrakesControllerFullServicePressureDrop ( 26psi )
                TrainBrakesControllerMaxApplicationRate ( 10psi/s )
                TrainBrakesControllerMaxReleaseRate ( 10psi/s )
                VigilanceMonitor ( MonitoringDeviceAlarmTimeLimit ( 2s ) MonitoringDeviceMonitorTimeLimit ( 5s )
                    MonitoringDevicePenaltyTimeLimit ( 4s ) MonitoringDeviceAppliesEmergencyBrake ( 1 )
                    MonitoringDeviceResetOnZeroSpeed ( 0 ) MonitoringDeviceResetOnDirectionNeutral ( 0 )
                    MonitoringDeviceResetOnResetButton ( 1 ) )
                EngineControllers (
                    Throttle ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )
                    Brake_Engine ( 0 1 0.1 0 NumNotches ( 3
                        Notch ( 0 1 EngineBrakesControllerReleaseStart )
                        Notch ( 0.5 0 EngineBrakesControllerApplyStart )
                        Notch ( 1 0 EngineBrakesControllerApplyStart )
                    ) )
                    Brake_Train ( 0 1 0.1 0 NumNotches ( 3
                        Notch ( 0 0 TrainBrakesControllerReleaseStart )
                        Notch ( 0.1 1 TrainBrakesControllerApplyStart )
                        Notch ( 1 0 TrainBrakesControllerEmergencyStart )
                    ) )
                )
                """ + additionalEngineParameters, StringComparison.Ordinal).Replace("EngineControllers (", "EngineControllers ( " + additionalControllers, StringComparison.Ordinal).Replace("EngineControllers (", dynamicBrake
                    ? notchedDynamicBrake
                        ? "DynamicBrakesDelayTimeBeforeEngaging ( 0.25s ) EngineControllers ( Brake_Dynamic ( 0 1 0.1 0 NumNotches ( 4 Notch ( 0 0 Dummy ) Notch ( 0.25 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 1 0 Dummy ) ) )"
                        : "DynamicBrakesDelayTimeBeforeEngaging ( 0.25s ) EngineControllers ( Brake_Dynamic ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )"
                    : "EngineControllers (", StringComparison.Ordinal).Replace("Brake_Engine (", brakemanBrake
                    ? "Brake_Brakeman ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) ) Brake_Engine ("
                    : "Brake_Engine (", StringComparison.Ordinal), token).ConfigureAwait(false);
            if (addRearEngine)
            {
                string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("Engine ( UiD ( 0 ) EngineData ( BridgeEngine BridgeEngine ) )", """
                    Engine ( UiD ( 0 ) EngineData ( BridgeEngine BridgeEngine ) )
                    Engine ( UiD ( 1 ) EngineData ( BridgeEngine BridgeEngine ) )
                    """, StringComparison.Ordinal), token).ConfigureAwait(false);
            }
            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            return simulator;
        }
    }
}