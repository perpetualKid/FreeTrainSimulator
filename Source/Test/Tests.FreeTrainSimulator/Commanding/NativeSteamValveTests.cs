using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task SteamCabHandlesReplayExactMarkersAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamCabHandlesReplayExactMarkersAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            const string damper = "DampersFront ( 0 1 0.1 0.75 NumNotches ( 4 Notch ( 0 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 0.75 0 Dummy ) Notch ( 1 0 Dummy ) ) )";
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, string.Empty, damper, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            steam.DamperController.SetValue(0.75f);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-cab-handles-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
            (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
            Guid sessionId = Guid.NewGuid();
            CommandJournalRecording recording = null;
            try
            {
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
                steam.SetCutoffValue(-0.25f);
                live.Log.RequestReverserStep(true);
                steam.StartDamperDecrease();
                steam.StartFireboxDoorIncrease();
                live.Update(0.125);
                Guid held = Mark();
                SteamLocomotiveSaveState heldState = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(0.5f, heldState.DamperController.CurrentValue);
                Assert.IsGreaterThan(-0.25f, heldState.CutoffController.CurrentValue);
                Assert.IsGreaterThan(0f, heldState.FireboxDoorController.CurrentValue);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.BaselinePath));

                steam.StopReverseIncrease();
                steam.StopDamperDecrease();
                steam.StopFireboxDoorIncrease();
                SteamLocomotiveSaveState settledState = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreNotEqual(settledState.DamperController.CurrentValue, settledState.DamperController.IntermediateValue);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                Guid checkpoint = Mark();
                steam.SetCutoffPercent(25f);
                steam.SetDamperValue(1f);
                steam.SetFireboxDoorValue(0.5f);
                Guid neutral = Mark();
                SteamLocomotiveSaveState neutralState = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(MidpointDirection.N, steam.Direction);
                Assert.AreEqual(-100f, steam.Train.MUReverserPercent);
                live.Update(0.125);
                Guid applied = Mark();
                SteamLocomotiveSaveState appliedState = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(22.5f, steam.Train.MUReverserPercent);
                Assert.AreEqual(MidpointDirection.Forward, steam.Direction);
                Assert.AreEqual(0.5f, appliedState.FireboxDoorController.CurrentValue);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                await AssertMarkerAsync(held, 1, heldState, true, MidpointDirection.Reverse, heldState.CutoffController.CurrentValue * 100f).ConfigureAwait(false);
                await AssertMarkerAsync(checkpoint, 2, settledState, false, MidpointDirection.Reverse, settledState.CutoffController.CurrentValue * 100f).ConfigureAwait(false);
                foreach (int segment in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(neutral, segment, neutralState, false, MidpointDirection.N, -100f).ConfigureAwait(false);
                    await AssertMarkerAsync(applied, segment, appliedState, false, MidpointDirection.Forward, 22.5f).ConfigureAwait(false);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }

            Guid Mark()
            {
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                return marker;
            }

            async Task AssertMarkerAsync(Guid marker, int segment, SteamLocomotiveSaveState expected, bool moving, MidpointDirection direction, float reverserPercent)
            {
                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, segment,
                    (profile, ct) => InitializeRetainedRecoveryAsync(live, profile, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                MSTSSteamLocomotive restored = (MSTSSteamLocomotive)replay.PlayerLocomotive;
                SteamLocomotiveSaveState actual = await ReadStateAsync(replay).ConfigureAwait(false);
                AssertController(expected.CutoffController, actual.CutoffController);
                AssertController(expected.DamperController, actual.DamperController);
                AssertController(expected.FireboxDoorController, actual.FireboxDoorController);
                Assert.AreEqual(direction, restored.Direction);
                Assert.AreEqual(reverserPercent, restored.Train.MUReverserPercent);
                Assert.AreEqual(moving ? 1f : 0f, restored.CutoffController.UpdateValue);
                Assert.AreEqual(moving ? -1f : 0f, restored.DamperController.UpdateValue);
                Assert.AreEqual(moving ? 1f : 0f, restored.FireboxDoorController.UpdateValue);
            }

            static void AssertController(ControllerSaveState expected, ControllerSaveState actual)
            {
                Assert.AreEqual(expected.CurrentValue, actual.CurrentValue);
                Assert.AreEqual(expected.IntermediateValue, actual.IntermediateValue);
            }

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) =>
                (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        [TestMethod]
        public async Task SteamCabHandleWithOpenRegulatorStopsOnlyJournalCaptureAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamCabHandleWithOpenRegulatorStopsOnlyJournalCaptureAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            steam.SetThrottleValue(0.25f);
            Assert.AreEqual(0.25f, steam.ThrottleController.CurrentValue);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-cab-open-regulator-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                steam.SetCutoffValue(-0.25f);

                Assert.AreEqual(-0.25f, steam.CutoffController.CurrentValue);
                Assert.IsTrue(recording.RecordingFailed);
                Assert.IsFalse(live.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                ReplayEntry<SteamHandleRequest> entry = Assert.IsInstanceOfType<ReplayEntry<SteamHandleRequest>>(live.Log.ReplayHistory[^1]);
                Assert.AreEqual(SteamHandleControl.Cutoff, entry.Payload.Control);
                Assert.AreEqual(SteamHandleAction.SetValue, entry.Payload.Action);
                Assert.AreEqual(-0.25f, entry.Payload.Value);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task SteamValvesJournalPreservesStateAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamValvesJournalPreservesStateAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-valve-journal-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ToggleSteamValve(SteamValve.CylinderCocks);
                live.Log.ToggleSteamValve(SteamValve.CompoundBypass);
                live.Update(0.125);
                Assert.IsTrue(recording.RecordingActive);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);

                MSTSSteamLocomotive liveSteam = (MSTSSteamLocomotive)live.PlayerLocomotive;
                live.Log.ToggleSteamValve(SteamValve.Blowdown);
                Guid open = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(open));
                float openEffort = liveSteam.MaxTractiveEffortLbf;
                SteamLocomotiveSaveState openState = (await liveSteam.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                live.Update(0.125);
                SteamLocomotiveSaveState steppedState = (await liveSteam.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                Assert.IsLessThan(openState.BoilerMass, steppedState.BoilerMass);
                live.Log.ToggleSteamValve(SteamValve.Blowdown);
                live.Log.ToggleSteamValve(SteamValve.CompoundBypass);
                live.Log.ToggleSteamValve(SteamValve.CylinderCocks);
                float closedEffort = liveSteam.MaxTractiveEffortLbf;
                Assert.AreNotEqual(openEffort, closedEffort);
                Guid closed = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(closed));
                double closeClock = live.ClockTime;
                live.Update(0.125);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int segment in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(open, segment, true).ConfigureAwait(false);
                    await AssertMarkerAsync(closed, segment, false).ConfigureAwait(false);
                }

                (Simulation recovered, bool incomplete) = await CommandLog.RecoverCommandJournalAsync([root, next], 0.125, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.IsFalse(incomplete);
                Assert.AreEqual(closeClock, recovered.ClockTime);
                MSTSSteamLocomotive recoveredSteam = (MSTSSteamLocomotive)recovered.PlayerLocomotive;
                Assert.IsTrue(recoveredSteam.BlowdownValveOpen, "Recovery excludes the close commands at the cutoff clock.");
                Assert.IsTrue(recoveredSteam.CylinderCocksAreOpen);
                Assert.IsTrue(recoveredSteam.CylinderCompoundOn);
                SteamLocomotiveSaveState recoveredState = (await recoveredSteam.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                Assert.AreEqual(steppedState.BoilerMass, recoveredState.BoilerMass);
                Assert.AreEqual(steppedState.BoilerHeat, recoveredState.BoilerHeat);

                async Task AssertMarkerAsync(Guid marker, int segment, bool valvesOpen)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, segment, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    MSTSSteamLocomotive steam = (MSTSSteamLocomotive)replay.PlayerLocomotive;
                    Assert.AreEqual(valvesOpen, steam.CylinderCocksAreOpen);
                    Assert.AreEqual(valvesOpen, steam.CylinderCompoundOn);
                    Assert.AreEqual(valvesOpen, steam.BlowdownValveOpen);
                    Assert.AreEqual(valvesOpen ? openEffort : closedEffort, steam.MaxTractiveEffortLbf);
                    SteamLocomotiveSaveState expected = valvesOpen ? openState : steppedState;
                    SteamLocomotiveSaveState state = (await steam.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                    Assert.AreEqual(expected.BoilerMass, state.BoilerMass);
                    Assert.AreEqual(expected.BoilerHeat, state.BoilerHeat);
                    Assert.AreEqual(expected.PreviousBoilerHeatOut, state.PreviousBoilerHeatOut, $"Segment {segment}, valves open: {valvesOpen}");
                    Assert.AreEqual(expected.HeatRatio, state.HeatRatio, $"Segment {segment}, valves open: {valvesOpen}");
                    Assert.AreEqual(expected.PressureRatio, state.PressureRatio, $"Segment {segment}, valves open: {valvesOpen}");
                    Assert.AreEqual(expected.BurnRate, state.BurnRate, $"Segment {segment}, valves open: {valvesOpen}");
                    Assert.AreEqual(expected.BurnRateFilterValue, state.BurnRateFilterValue);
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
        public async Task SteamValvesReplayFromOriginAndFreshCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamValvesReplayFromOriginAndFreshCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            await VerifyValvesAndSwitchesAsync(simulator, token).ConfigureAwait(false);
        }

        [TestMethod]
        public async Task SteamValveJournalDistinguishesIgnoredAndUnsupportedInputsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamValveJournalDistinguishesIgnoredAndUnsupportedInputsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Geared, "SteamFiremanIsMechanicalStoker ( 1 )", token).ConfigureAwait(false);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-valve-admission-");
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
                steam.StartBlowerIncrease();
                InvalidOperationException unsettled = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                {
                    CommandJournalRecording unexpected = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                    await unexpected.StopAsync().ConfigureAwait(false);
                }).ConfigureAwait(false);
                Assert.Contains("settled steam controls", unsettled.Message);
                steam.StopBlowerIncrease();
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    live.Log.ToggleSteamValve(SteamValve.CompoundBypass);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.IsFalse(steam.CylinderCompoundOn);
                    Assert.IsFalse(steam.BlowdownValveOpen);

                    live.Log.ToggleSteamValve(SteamValve.Blowdown);
                    Assert.IsTrue(steam.BlowdownValveOpen);
                    Assert.IsFalse(recording.RecordingActive);
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private Task<Simulation> CreateSteamExploreAsync(SteamEngineType engineType, CancellationToken token) => CreateSteamExploreAsync(engineType, string.Empty, token);

        [TestMethod]
        public async Task SteamFiringJournalPreservesInjectorDebitAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamFiringJournalPreservesInjectorDebitAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            steam.Injector1Controller.SetValue(1f);
            steam.SetBlowerValue(0.5f);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-firing-journal-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector1);
                Assert.IsFalse(steam.Injector1IsOn);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector1);
                live.Update(0.125);
                live.Update(0.125);
                SteamLocomotiveSaveState pending = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.IsGreaterThan(0f, pending.PendingInjectorWaterDebit);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector1);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector2);
                Guid switchedMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(switchedMarker));
                live.Update(0.125);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
                live.Update(0.125);
                Guid debitedMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(debitedMarker));
                SteamLocomotiveSaveState debited = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.IsGreaterThan(pending.CumulativeWaterConsumption, debited.CumulativeWaterConsumption);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                // Profile changes after recording must not change the auto-fireman's next blower update.
                live.UserSettings.SteamHotStart = !debited.HotStart.Value;
                foreach (int segment in new[] { 1, 2 })
                {
                    SteamLocomotiveSaveState switched = await ReplayStateAsync(switchedMarker, segment).ConfigureAwait(false);
                    Assert.IsTrue(switched.ManualFiring);
                    Assert.IsFalse(switched.Injector1Active);
                    Assert.IsTrue(switched.Injector2Active);
                    Assert.AreEqual(pending.PendingInjectorWaterDebit, switched.PendingInjectorWaterDebit);

                    SteamLocomotiveSaveState restored = await ReplayStateAsync(debitedMarker, segment).ConfigureAwait(false);
                    Assert.IsFalse(restored.ManualFiring);
                    Assert.AreEqual(debited.HotStart, restored.HotStart);
                    Assert.AreEqual(debited.BlowerBurnEffect, restored.BlowerBurnEffect);
                    Assert.AreEqual(debited.CumulativeWaterConsumption, restored.CumulativeWaterConsumption);
                    Assert.AreEqual(debited.CurrentLocoTenderWaterVolume, restored.CurrentLocoTenderWaterVolume);
                    Assert.AreEqual(debited.BoilerMass, restored.BoilerMass);
                    Assert.AreEqual(debited.BoilerHeat, restored.BoilerHeat);
                    Assert.AreEqual(debited.BurnRate, restored.BurnRate);
                    Assert.AreEqual(debited.BurnRateFilterValue, restored.BurnRateFilterValue);
                }

                async Task<SteamLocomotiveSaveState> ReplayStateAsync(Guid marker, int segment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return await ReadStateAsync(replay).ConfigureAwait(false);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) => (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task SteamInjectorFlowJournalReplaysDeliveryAndDebitAsync(bool notched)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamInjectorFlowJournalReplaysDeliveryAndDebitAsync), [notched], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string injector = notched ? "Injector2Water ( 0 1 0.1 0 NumNotches ( 4 Notch ( 0 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 0.75 0 Dummy ) Notch ( 1 0 Dummy ) ) )" : string.Empty;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, string.Empty, injector, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-injector-flow-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
                steam.SetInjector1Value(0.75f);
                steam.SetInjector2Value(0.75f);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector1);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector2);
                live.Update(0.125);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);

                steam.StartInjector1Increase();
                steam.StartInjector2Decrease();
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "held");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                    await live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                live.Update(0.125);
                Guid held = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(held));
                steam.StopInjector1Decrease();
                steam.StopInjector2Increase();
                Guid released = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(released));
                float injector2Intermediate = steam.Injector2Controller.IntermediateValue;
                Assert.AreEqual(notched, injector2Intermediate != steam.Injector2Controller.CurrentValue);
                (string JournalPath, string BaselinePath) stopped = RetainedPair(directory.FullName, "stopped");
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, stopped.JournalPath, stopped.BaselinePath, token).ConfigureAwait(false);
                live.Update(0.125);
                SteamLocomotiveSaveState delivered = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.IsGreaterThan(0.75, delivered.Injector1Fraction);
                Assert.IsLessThan(0.75, delivered.Injector2Fraction);
                Assert.IsGreaterThan(0f, delivered.PendingInjectorWaterDebit);
                live.Update(0.125);
                Guid debited = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(debited));
                SteamLocomotiveSaveState expected = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.IsGreaterThan(delivered.CumulativeWaterConsumption, expected.CumulativeWaterConsumption);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int segment in new[] { 1, 2, 3 })
                {
                    foreach (Guid marker in segment == 3 ? new[] { debited } : new[] { held, released, debited })
                    {
                        Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next, stopped], marker, sessionId, segment,
                            (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                        await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                        MSTSSteamLocomotive restored = (MSTSSteamLocomotive)replay.PlayerLocomotive;
                        Assert.AreEqual(marker == held ? 1f : 0f, restored.Injector1Controller.UpdateValue);
                        Assert.AreEqual(marker == held ? -1f : 0f, restored.Injector2Controller.UpdateValue);
                        Assert.AreEqual(expected.Injector1Controller.CurrentValue, restored.Injector1Controller.CurrentValue);
                        Assert.AreEqual(expected.Injector2Controller.CurrentValue, restored.Injector2Controller.CurrentValue);
                        Assert.AreEqual(injector2Intermediate, restored.Injector2Controller.IntermediateValue);
                        if (marker == held)
                        {
                            restored.StopInjector2Increase();
                            Assert.IsFalse(replay.Log.ReplayOwnsInput);
                            Assert.AreEqual(0f, restored.Injector1Controller.UpdateValue);
                            Assert.AreEqual(0f, restored.Injector2Controller.UpdateValue);
                        }
                        else if (marker == debited)
                        {
                            SteamLocomotiveSaveState actual = await ReadStateAsync(replay).ConfigureAwait(false);
                            Assert.AreEqual(expected.PendingInjectorWaterDebit, actual.PendingInjectorWaterDebit);
                            Assert.AreEqual(expected.CumulativeWaterConsumption, actual.CumulativeWaterConsumption);
                            Assert.AreEqual(expected.BoilerMass, actual.BoilerMass);
                            Assert.AreEqual(expected.BoilerHeat, actual.BoilerHeat);
                        }
                    }
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) =>
                (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        [TestMethod]
        public async Task SteamSnapshotPreservesWaterAlreadyDeliveredByInjectorAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamSnapshotPreservesWaterAlreadyDeliveredByInjectorAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
            live.Log.ToggleSteamFiringControl(SteamFiringControl.Injector1);
            steam.Injector1Controller.SetValue(1f);
            live.Update(0.125);
            live.Update(0.125);
            SteamLocomotiveSaveState pending = await ReadStateAsync(live).ConfigureAwait(false);
            Assert.IsGreaterThan(0f, pending.PendingInjectorWaterDebit);
            steam.CombinedTenderWaterVolumeUKG = 1f;
            byte[] baseline = MemoryPackSerializer.Serialize(await live.Snapshot().ConfigureAwait(false));
            live.Update(0.125);
            SteamLocomotiveSaveState expected = await ReadStateAsync(live).ConfigureAwait(false);
            Assert.IsGreaterThan(pending.CumulativeWaterConsumption, expected.CumulativeWaterConsumption);
            Assert.IsTrue(expected.WaterExhausted);

            Simulation restored = await RestoreSteamAsync(live, baseline, token).ConfigureAwait(false);
            Assert.AreEqual(1f, ((MSTSSteamLocomotive)restored.PlayerLocomotive).CombinedTenderWaterVolumeUKG, 0.00001f);
            restored.Update(0.125);
            SteamLocomotiveSaveState actual = await ReadStateAsync(restored).ConfigureAwait(false);
            Assert.AreEqual(expected.CumulativeWaterConsumption, actual.CumulativeWaterConsumption);
            Assert.AreEqual(expected.CurrentLocoTenderWaterVolume, actual.CurrentLocoTenderWaterVolume);
            Assert.IsTrue(actual.WaterExhausted);

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) => (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        private Task<Simulation> CreateSteamExploreAsync(SteamEngineType engineType, string engineOptions, CancellationToken token) =>
            CreateSteamExploreAsync(engineType, engineOptions, string.Empty, token);

        private async Task<Simulation> CreateSteamExploreAsync(SteamEngineType engineType, string engineOptions, string controllerOptions, CancellationToken token)
        {
            string gearing = engineType == SteamEngineType.Geared ? "ORTSSteamGearType ( Select ) ORTSSteamGearRatio ( 9 4.5 )" : string.Empty;
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));
            string engine = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
            await File.WriteAllTextAsync(engine, $"""
                SIMISA@@@@@@@@@@JINX0D0t______
                Wagon ( BridgeEngine
                    Type ( Engine )
                    Size ( 3m 4m 10m )
                    Mass ( 40t )
                    WheelRadius ( 0.5m )
                    NumWheels ( 4 )
                    BrakeEquipmentType ( "Triple_valve, Auxilary_reservoir, Emergency_brake_reservoir" )
                    BrakeSystemType ( Air_single_pipe )
                    MaxBrakeForce ( 40kN )
                )
                Engine ( BridgeEngine
                    Type ( Steam )
                    MaxVelocity ( 30m/s )
                    ORTSSteamLocomotiveType ( {engineType} )
                    {gearing}
                    {engineOptions}
                    WheelRadius ( 30in )
                    NumCylinders ( 2 )
                    CylinderDiameter ( 18in )
                    CylinderStroke ( 24in )
                    LPNumCylinders ( 2 )
                    LPCylinderDiameter ( 26in )
                    LPCylinderStroke ( 24in )
                    MaxBoilerPressure ( 180psi )
                    BoilerVolume ( 150 )
                    ORTSGrateArea ( 20 )
                    ORTSEvaporationArea ( 900 )
                    IsTenderRequired ( 0 )
                    MaxTenderCoalMass ( 3t )
                    MaxTenderWaterMass ( 8t )
                    ShovelCoalMass ( 7kg )
                    EngineControllers ( Regulator ( 0 1 0.1 0 NumNotches ( 0 ) ) {controllerOptions} )
                )
                """, token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            simulator.SetExplore(await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false), fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            return simulator;
        }

        private static async Task VerifyValvesAndSwitchesAsync(Simulation simulator, CancellationToken token)
        {
            MSTSSteamLocomotive live = Assert.IsInstanceOfType<MSTSSteamLocomotive>(simulator.PlayerLocomotive);
            Assert.AreEqual(SteamEngineType.Compound, live.SteamEngineType);
            float closedEffort = live.MaxTractiveEffortLbf;
            Assert.IsTrue(float.IsFinite(closedEffort));
            Assert.IsGreaterThan(0f, closedEffort);
            AssertValves(live, false, closedEffort);

            MSTSSteamLocomotiveViewer steamViewer = CreateSteamViewer(simulator, out Viewer viewer);
            CabViewDiscreteRenderer cocks = CreateCabPointerControl(viewer, CabViewControlType.Cyl_Cocks, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer bypass = CreateCabPointerControl(viewer, CabViewControlType.Orts_Cyl_Comp, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer blowdown = CreateCabPointerControl(viewer, CabViewControlType.Orts_BlowDown_Valve, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer injector1 = CreateCabPointerControl(viewer, CabViewControlType.Steam_Inj1, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer injector2 = CreateCabPointerControl(viewer, CabViewControlType.Steam_Inj2, CabViewControlStyle.OnOff, out _);
            double origin = simulator.ClockTime;
            byte[] baseline = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-valves-");
            try
            {
                steamViewer.RegisterUserCommandHandling();
                Click(injector1);
                Press(UserCommand.ControlInjector2);
                AssertInjectors(live, false);
                Assert.IsEmpty(simulator.Log.ReplayHistory);

                Press(UserCommand.ControlFiring);
                Click(injector1);
                Assert.IsTrue(live.Injector1IsOn);
                Assert.IsFalse(live.Injector2IsOn);
                Press(UserCommand.ControlInjector2);
                AssertInjectors(live, true);
                ClickValves();
                float openEffort = live.MaxTractiveEffortLbf;
                Assert.IsTrue(float.IsFinite(openEffort));
                Assert.IsGreaterThan(0f, openEffort);
                Assert.AreNotEqual(closedEffort, openEffort);
                AssertValves(live, true, openEffort);
                Assert.HasCount(6, simulator.Log.ReplayHistory);
                byte[] checkpoint = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
                await simulator.Log.CaptureReplaySave(Path.Combine(directory.FullName, "steam-A" + FileNameExtensions.ReplayFile), origin).PublishAsync(token).ConfigureAwait(false);

                simulator.Update(1);
                double end = simulator.ClockTime;
                Press(UserCommand.ControlInjector1);
                Assert.IsFalse(live.Injector1IsOn);
                Assert.IsTrue(live.Injector2IsOn);
                Click(injector2);
                Press(UserCommand.ControlFiring);
                Assert.HasCount(10, simulator.Log.ReplayHistory);
                Press(UserCommand.ControlInjector1);
                AssertInjectors(live, false);
                Assert.HasCount(10, simulator.Log.ReplayHistory);
                ClickValves();
                AssertValves(live, false, closedEffort);
                string path = Path.Combine(directory.FullName, "steam-B" + FileNameExtensions.ReplayFile);
                await simulator.Log.CaptureReplaySave(path, end).PublishAsync(token).ConfigureAwait(false);

                Simulation fromOrigin = await RestoreSteamAsync(simulator, baseline, token).ConfigureAwait(false);
                MSTSSteamLocomotive originLocomotive = (MSTSSteamLocomotive)fromOrigin.PlayerLocomotive;
                AssertValves(originLocomotive, false, closedEffort);
                await fromOrigin.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                fromOrigin.Log.PrepareManualReplay(0);
                Assert.HasCount(14, fromOrigin.PendingReplayEntries);
                fromOrigin.Log.BeginReplay(false, 0);
                fromOrigin.Update(0);
                AssertValves(originLocomotive, true, openEffort);
                AssertInjectors(originLocomotive, true);
                fromOrigin.Update(end - origin);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromOrigin.Log.Status);
                AssertValves(originLocomotive, false, closedEffort);
                AssertInjectors(originLocomotive, false);

                Simulation fromSave = await RestoreSteamAsync(simulator, checkpoint, token).ConfigureAwait(false);
                MSTSSteamLocomotive savedLocomotive = (MSTSSteamLocomotive)fromSave.PlayerLocomotive;
                AssertValves(savedLocomotive, true, openEffort);
                AssertInjectors(savedLocomotive, true);
                int injector1OnEvents = 0;
                int injector2OnEvents = 0;
                int firemanSoundOffEvents = 0;
                savedLocomotive.OnCarSound += (_, args) =>
                {
                    switch (args.SoundEvent)
                    {
                        case TrainEvent.WaterInjector1On: injector1OnEvents++; break;
                        case TrainEvent.WaterInjector2On: injector2OnEvents++; break;
                        case TrainEvent.AIFiremanSoundOff: firemanSoundOffEvents++; break;
                    }
                };
                await fromSave.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                int start = fromSave.Log.FindReplayCheckpoint(marker => marker.FileStem == "steam-A");
                Assert.IsGreaterThanOrEqualTo(0, start);
                fromSave.Log.PrepareManualReplay(start + 1);
                Assert.HasCount(7, fromSave.PendingReplayEntries);
                fromSave.Log.BeginReplay(false, 0);
                double halfStep = (end - origin) / 2;
                fromSave.Update(halfStep);
                Assert.AreEqual(1, injector1OnEvents);
                Assert.AreEqual(1, injector2OnEvents);
                Assert.AreEqual(1, firemanSoundOffEvents);
                fromSave.Update(halfStep);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromSave.Log.Status);
                AssertValves(savedLocomotive, false, closedEffort);
                AssertInjectors(savedLocomotive, false);
                Assert.IsFalse((await savedLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState.ManualFiring);
                Assert.AreEqual(1, injector1OnEvents);
                Assert.AreEqual(1, injector2OnEvents);
                Assert.AreEqual(1, firemanSoundOffEvents);
            }
            finally
            {
                steamViewer.UnregisterUserCommandHandling();
                directory.Delete(recursive: true);
            }

            void ClickValves()
            {
                foreach (CabViewDiscreteRenderer control in new[] { cocks, bypass, blowdown })
                    Click(control);
            }

            void Press(UserCommand command) => TriggerKey(viewer, command, KeyEventType.KeyPressed);

            static void Click(CabViewDiscreteRenderer control)
            {
                control.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                control.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
            }

            static void AssertValves(MSTSSteamLocomotive locomotive, bool open, float effort)
            {
                Assert.AreEqual(open, locomotive.CylinderCocksAreOpen);
                Assert.AreEqual(open, locomotive.CylinderCompoundOn);
                Assert.AreEqual(open, locomotive.BlowdownValveOpen);
                Assert.AreEqual(effort, locomotive.MaxTractiveEffortLbf);
            }

            static void AssertInjectors(MSTSSteamLocomotive locomotive, bool enabled)
            {
                Assert.AreEqual(enabled, locomotive.Injector1IsOn);
                Assert.AreEqual(enabled, locomotive.Injector2IsOn);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task SteamBlowerJournalPreservesMotionAndTakeoverAsync(bool notched)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamBlowerJournalPreservesMotionAndTakeoverAsync), [notched], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string blower = notched ? "Blower ( 0 1 0.1 0 NumNotches ( 4 Notch ( 0 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 0.75 0 Dummy ) Notch ( 1 0 Dummy ) ) )" : string.Empty;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, string.Empty, blower, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-blower-journal-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
                (string JournalPath, string BaselinePath) stopped = RetainedPair(directory.FullName, "stopped");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
                steam.SetBlowerValue(0.5f);
                live.Update(0.125);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);

                steam.StartBlowerIncrease();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                live.Update(0.125);
                float heldValue = steam.BlowerController.CurrentValue;
                Assert.IsGreaterThan(0.5f, heldValue);
                Guid held = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(held));
                steam.StopBlowerDecrease();
                Guid released = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(released));
                steam.StartBlowerDecrease();
                live.Update(0.125);
                steam.StopBlowerIncrease();
                float finalValue = steam.BlowerController.CurrentValue;
                float finalIntermediate = steam.BlowerController.IntermediateValue;
                Assert.IsLessThan(heldValue, finalValue);
                Assert.AreEqual(notched, finalIntermediate != finalValue);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, stopped.JournalPath, stopped.BaselinePath, token).ConfigureAwait(false);
                Guid settled = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(settled));
                SteamLocomotiveSaveState expected = (await steam.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                Assert.IsGreaterThan(0f, expected.BlowerSteamUsage);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int segment in new[] { 1, 2, 3 })
                {
                    foreach (Guid marker in segment == 3 ? new[] { settled } : new[] { held, released, settled })
                    {
                        Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next, stopped], marker, sessionId, segment,
                            (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                        await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                        MSTSSteamLocomotive restored = (MSTSSteamLocomotive)replay.PlayerLocomotive;
                        Assert.AreEqual(marker == settled ? finalValue : heldValue, restored.BlowerController.CurrentValue);
                        Assert.AreEqual(marker == held ? 1f : 0f, restored.BlowerController.UpdateValue);
                        if (marker == held)
                        {
                            Assert.IsTrue(replay.Log.ReplayOwnsInput);
                            restored.StopBlowerDecrease();
                            Assert.IsFalse(replay.Log.ReplayOwnsInput);
                            replay.Update(0.125);
                            Assert.AreEqual(heldValue, restored.BlowerController.CurrentValue);
                        }
                        else if (marker == settled)
                        {
                            Assert.AreEqual(finalIntermediate, restored.BlowerController.IntermediateValue);
                            SteamLocomotiveSaveState actual = (await restored.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                            Assert.AreEqual(expected.BlowerSteamUsage, actual.BlowerSteamUsage);
                            Assert.AreEqual(expected.BoilerHeat, actual.BoilerHeat);
                        }
                    }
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
        [DataRow(false)]
        [DataRow(true)]
        public async Task SteamFiringRateJournalReplaysCoalFeedAsync(bool notched)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamFiringRateJournalReplaysCoalFeedAsync), [notched], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string shovel = notched ? "Shovel ( 0 1 0.1 0.75 NumNotches ( 4 Notch ( 0 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 0.75 0 Dummy ) Notch ( 1 0 Dummy ) ) )" : string.Empty;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, string.Empty, shovel, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = (MSTSSteamLocomotive)live.PlayerLocomotive;
            steam.FiringRateController.SetValue(0.75f);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-firing-rate-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.ToggleSteamFiringControl(SteamFiringControl.ManualFiring);
                live.Update(0.125);
                SteamLocomotiveSaveState initial = await ReadStateAsync(live).ConfigureAwait(false);
                steam.StartFiringRateDecrease();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                    await live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                live.Update(0.125);
                Guid held = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(held));
                steam.StopFiringRateIncrease();
                Guid released = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(released));
                SteamLocomotiveSaveState stopped = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.IsLessThan(initial.FiringRateController.CurrentValue, stopped.FiringRateController.CurrentValue);
                Assert.AreEqual(notched, stopped.FiringRateController.IntermediateValue != stopped.FiringRateController.CurrentValue);
                float? stoppedIntermediate = stopped.FiringRateController.IntermediateValue;
                foreach (float invalidPosition in new[] { float.NaN, -0.1f, 1.1f })
                {
                    stopped.FiringRateController.IntermediateValue = invalidPosition;
                    await steam.FiringRateController.Restore(stopped.FiringRateController).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                        await live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token).ConfigureAwait(false)).ConfigureAwait(false);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.IsFalse(File.Exists(refused.BaselinePath));
                }
                stopped.FiringRateController.IntermediateValue = stoppedIntermediate;
                await steam.FiringRateController.Restore(stopped.FiringRateController).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                Guid checkpoint = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(checkpoint));
                steam.StartFiringRateIncrease();
                live.Update(0.5);
                steam.StopFiringRateDecrease();
                live.Update(0.5);
                Guid fed = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(fed));
                SteamLocomotiveSaveState expected = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.IsGreaterThan(stopped.FiringRateController.CurrentValue, expected.FiringRateController.CurrentValue);
                Assert.AreEqual(expected.FiringRateController.CurrentValue, (float)expected.FuelRateSmoothed);
                Assert.IsGreaterThan(stopped.FireMass, expected.FireMass);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach ((Guid Marker, int Segment) selection in new[] { (held, 1), (released, 1), (checkpoint, 2), (fed, 1), (fed, 2) })
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], selection.Marker, sessionId, selection.Segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    MSTSSteamLocomotive restored = (MSTSSteamLocomotive)replay.PlayerLocomotive;
                    SteamLocomotiveSaveState actual = await ReadStateAsync(replay).ConfigureAwait(false);
                    SteamLocomotiveSaveState reference = selection.Marker == fed ? expected : stopped;
                    Assert.AreEqual(reference.FiringRateController.CurrentValue, actual.FiringRateController.CurrentValue);
                    Assert.AreEqual(reference.FiringRateController.IntermediateValue, actual.FiringRateController.IntermediateValue);
                    Assert.AreEqual(reference.FuelRateSmoothed, actual.FuelRateSmoothed);
                    Assert.AreEqual(reference.FireMass, actual.FireMass);
                    Assert.AreEqual(reference.TenderCoalMass, actual.TenderCoalMass);
                    Assert.AreEqual(selection.Marker == held ? -1f : 0f, restored.FiringRateController.UpdateValue);
                    if (selection.Marker == held)
                    {
                        Assert.IsTrue(replay.Log.ReplayOwnsInput);
                        restored.StopFiringRateIncrease();
                        Assert.IsFalse(replay.Log.ReplayOwnsInput);
                        replay.Update(0.125);
                        Assert.AreEqual(stopped.FiringRateController.IntermediateValue.Value, restored.FiringRateController.IntermediateValue);
                    }
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) =>
                (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        [TestMethod]
        public async Task SteamFiremanJournalReplaysOrdersAndCoalAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamFiremanJournalReplaysOrdersAndCoalAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-fireman-journal-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.RequestSteamFiremanAction(SteamFiremanAction.StartAddingFuel);
                Assert.AreEqual(AiFiringOrder.AddFuel, (await ReadStateAsync(live).ConfigureAwait(false)).AiFiringOrder);
                live.Update(0.125);
                Assert.IsTrue((await ReadStateAsync(live).ConfigureAwait(false)).AiFiringOverride);
                live.Log.RequestSteamFiremanAction(SteamFiremanAction.ShovelCoal);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                double massBeforeShovel = (await ReadStateAsync(live).ConfigureAwait(false)).FireMass;
                live.Log.RequestSteamFiremanAction(SteamFiremanAction.ShovelCoal);
                live.Log.RequestSteamFiremanAction(SteamFiremanAction.StopAddingFuel);
                Guid stopped = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(stopped));
                SteamLocomotiveSaveState stopState = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(massBeforeShovel + 7, stopState.FireMass, 0.001);
                Assert.AreEqual(AiFiringOrder.StopAddingFuel, stopState.AiFiringOrder);
                live.Update(0.125);
                live.Log.RequestSteamFiremanAction(SteamFiremanAction.Reset);
                Guid reset = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(reset));
                SteamLocomotiveSaveState resetState = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(AiFiringOrder.None, resetState.AiFiringOrder);
                Assert.AreEqual(0.0035f, (float)resetState.BurnRate);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int segment in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(stopped, segment, stopState).ConfigureAwait(false);
                    await AssertMarkerAsync(reset, segment, resetState).ConfigureAwait(false);
                }

                async Task AssertMarkerAsync(Guid marker, int segment, SteamLocomotiveSaveState expected)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    SteamLocomotiveSaveState actual = await ReadStateAsync(replay).ConfigureAwait(false);
                    Assert.AreEqual(expected.FireMass, actual.FireMass);
                    Assert.AreEqual(expected.AiFiringOrder, actual.AiFiringOrder);
                    Assert.AreEqual(expected.AiFiringOverride, actual.AiFiringOverride);
                    Assert.AreEqual(expected.BurnRate, actual.BurnRate);
                    Assert.AreEqual(expected.SmokeColorFilterValue, actual.SmokeColorFilterValue);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) =>
                (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        [TestMethod]
        public async Task SteamFiremanReplaysCoalAndOrdersFromOriginAndCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamFiremanReplaysCoalAndOrdersFromOriginAndCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            MSTSSteamLocomotiveViewer steamViewer = CreateSteamViewer(simulator, out Viewer viewer);
            byte[] baseline = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
            double origin = simulator.ClockTime;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-fireman-");
            try
            {
                steamViewer.RegisterUserCommandHandling();
                Press(UserCommand.ControlAIFireOn);
                Assert.AreEqual(AiFiringOrder.AddFuel, (await ReadSteamAsync(simulator).ConfigureAwait(false)).AiFiringOrder);
                simulator.Update(1);
                double first = simulator.ClockTime;
                Assert.IsTrue((await ReadSteamAsync(simulator).ConfigureAwait(false)).AiFiringOverride);

                Press(UserCommand.ControlFiring);
                Press(UserCommand.ControlAIFireOff);
                SteamLocomotiveSaveState before = await ReadSteamAsync(simulator).ConfigureAwait(false);
                Assert.AreEqual(AiFiringOrder.StopAddingFuel, before.AiFiringOrder);
                Press(UserCommand.ControlFireShovelFull);
                Press(UserCommand.ControlFireShovelFull);
                SteamLocomotiveSaveState after = await ReadSteamAsync(simulator).ConfigureAwait(false);
                Assert.AreEqual(before.FireMass + 14, after.FireMass, 0.001);

                byte[] checkpoint = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
                await simulator.Log.CaptureReplaySave(Path.Combine(directory.FullName, "fire-A" + FileNameExtensions.ReplayFile), first).PublishAsync(token).ConfigureAwait(false);
                simulator.Update(1);
                double end = simulator.ClockTime;
                double massBeforeSuffix = (await ReadSteamAsync(simulator).ConfigureAwait(false)).FireMass;
                Press(UserCommand.ControlAIFireReset);
                Press(UserCommand.ControlFireShovelFull);
                SteamLocomotiveSaveState final = await ReadSteamAsync(simulator).ConfigureAwait(false);
                Assert.AreEqual(massBeforeSuffix + 7, final.FireMass, 0.001);
                Assert.AreEqual(AiFiringOrder.None, final.AiFiringOrder);
                Assert.IsTrue(final.AiFiringOverride);
                string path = Path.Combine(directory.FullName, "fire-B" + FileNameExtensions.ReplayFile);
                await simulator.Log.CaptureReplaySave(path, end).PublishAsync(token).ConfigureAwait(false);

                Simulation fromOrigin = await RestoreSteamAsync(simulator, baseline, token).ConfigureAwait(false);
                await fromOrigin.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                fromOrigin.Log.PrepareManualReplay(0);
                fromOrigin.Log.BeginReplay(false, 0);
                fromOrigin.Update(0);
                Assert.AreEqual(AiFiringOrder.AddFuel, (await ReadSteamAsync(fromOrigin).ConfigureAwait(false)).AiFiringOrder);
                fromOrigin.Update(first - origin);
                await AssertStateAsync(after, fromOrigin).ConfigureAwait(false);
                Assert.AreEqual(after.FireMass, (await ReadSteamAsync(fromOrigin).ConfigureAwait(false)).FireMass, 0.05);
                fromOrigin.Update(end - first);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromOrigin.Log.Status);
                await AssertStateAsync(final, fromOrigin).ConfigureAwait(false);

                Simulation fromSave = await RestoreSteamAsync(simulator, checkpoint, token).ConfigureAwait(false);
                Assert.AreEqual(after.FireMass, (await ReadSteamAsync(fromSave).ConfigureAwait(false)).FireMass);
                await AssertStateAsync(after, fromSave).ConfigureAwait(false);
                await fromSave.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                int start = fromSave.Log.FindReplayCheckpoint(marker => marker.FileStem == "fire-A");
                Assert.IsGreaterThanOrEqualTo(0, start);
                fromSave.Log.PrepareManualReplay(start + 1);
                Assert.HasCount(3, fromSave.PendingReplayEntries);
                fromSave.Log.BeginReplay(false, 0);
                fromSave.Update(end - first);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromSave.Log.Status);
                await AssertStateAsync(final, fromSave).ConfigureAwait(false);

                Simulation withoutShovel = await RestoreSteamAsync(simulator, checkpoint, token).ConfigureAwait(false);
                await withoutShovel.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                withoutShovel.Log.PrepareManualReplay(start + 1);
                IReplayEntry reset = withoutShovel.PendingReplayEntries[0];
                IReplayEntry terminalMarker = withoutShovel.PendingReplayEntries[2];
                withoutShovel.PendingReplayEntries.Clear();
                withoutShovel.PendingReplayEntries.Add(reset);
                withoutShovel.PendingReplayEntries.Add(terminalMarker);
                withoutShovel.Log.BeginReplay(false, 0);
                withoutShovel.Update(end - first);
                Assert.AreEqual(ReplayPlaybackState.Complete, withoutShovel.Log.Status);
                double controlMass = (await ReadSteamAsync(withoutShovel).ConfigureAwait(false)).FireMass;
                Assert.AreEqual(controlMass + 7, (await ReadSteamAsync(fromSave).ConfigureAwait(false)).FireMass, 0.001);
            }
            finally
            {
                steamViewer.UnregisterUserCommandHandling();
                directory.Delete(recursive: true);
            }

            void Press(UserCommand command) => TriggerKey(viewer, command, KeyEventType.KeyPressed);

            static async Task<SteamLocomotiveSaveState> ReadSteamAsync(Simulation target) =>
                (await target.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;

            static async Task AssertStateAsync(SteamLocomotiveSaveState expected, Simulation target)
            {
                SteamLocomotiveSaveState actual = await ReadSteamAsync(target).ConfigureAwait(false);
                Assert.AreEqual(expected.AiFiringOrder, actual.AiFiringOrder);
                Assert.AreEqual(expected.AiFiringOverride, actual.AiFiringOverride);
            }
        }

        [TestMethod]
        public async Task SteamGearJournalPreservesSelectedGearAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamGearJournalPreservesSelectedGearAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Geared, token).ConfigureAwait(false);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-gear-journal-");
            CommandJournalRecording recording = null;
            try
            {
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.RequestSteamGear(true, () => { });
                live.Log.RequestSteamGear(true, () => throw new AssertFailedException("The high end stop must not claim input."));
                SteamLocomotiveSaveState high = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(SteamGearPosition.High, high.SteamGearPosition);
                live.Update(0.125);
                Assert.IsTrue(recording.RecordingActive);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                Guid highMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(highMarker));
                live.Log.RequestSteamGear(false, () => { });
                live.Log.RequestSteamGear(false, () => { });
                live.Log.RequestSteamGear(false, () => throw new AssertFailedException("The neutral end stop must not claim input."));
                live.Update(0.125);
                SteamLocomotiveSaveState neutral = await ReadStateAsync(live).ConfigureAwait(false);
                Assert.AreEqual(SteamGearPosition.Neutral, neutral.SteamGearPosition);
                Guid neutralMarker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(neutralMarker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int segment in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(highMarker, segment, high).ConfigureAwait(false);
                    await AssertMarkerAsync(neutralMarker, segment, neutral).ConfigureAwait(false);
                }

                async Task AssertMarkerAsync(Guid marker, int segment, SteamLocomotiveSaveState expected)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    SteamLocomotiveSaveState actual = await ReadStateAsync(replay).ConfigureAwait(false);
                    Assert.AreEqual(expected.SteamGearPosition, actual.SteamGearPosition);
                    Assert.AreEqual(expected.Gearing.GearRatio, actual.Gearing.GearRatio);
                    Assert.AreEqual(expected.Gearing.MaxTractiveEffortLbf, actual.Gearing.MaxTractiveEffortLbf);
                    Assert.AreEqual(expected.Gearing.DavisA, actual.Gearing.DavisA);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static async Task<SteamLocomotiveSaveState> ReadStateAsync(Simulation simulator) =>
                (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task SteamGearReplaysFromOriginAndFreshCheckpointAsync(bool high)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamGearReplaysFromOriginAndFreshCheckpointAsync), [high], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Geared, token).ConfigureAwait(false);
            MSTSSteamLocomotiveViewer steamViewer = CreateSteamViewer(live, out Viewer viewer);
            UserCommand shift = high ? UserCommand.ControlGearUp : UserCommand.ControlGearDown;
            UserCommand reverse = high ? UserCommand.ControlGearDown : UserCommand.ControlGearUp;
            double origin = live.ClockTime;
            byte[] baseline = MemoryPackSerializer.Serialize(await live.Snapshot().ConfigureAwait(false));
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-gear-");
            steamViewer.RegisterUserCommandHandling();
            try
            {
                TriggerKey(viewer, shift, KeyEventType.KeyPressed);
                TriggerKey(viewer, shift, KeyEventType.KeyReleased);
                TriggerKey(viewer, shift, KeyEventType.KeyPressed);
                Assert.HasCount(1, live.Log.ReplayHistory);
                SteamLocomotiveSaveState first = await ReadGearingAsync(live).ConfigureAwait(false);
                Assert.AreEqual(high ? SteamGearPosition.High : SteamGearPosition.Neutral, first.SteamGearPosition);
                Assert.AreEqual(high ? 4.5f : 0f, first.Gearing.GearRatio);
                byte[] checkpoint = MemoryPackSerializer.Serialize(await live.Snapshot().ConfigureAwait(false));
                await live.Log.CaptureReplaySave(Path.Combine(directory.FullName, "gear-A" + FileNameExtensions.ReplayFile), origin).PublishAsync(token).ConfigureAwait(false);

                live.Update(1);
                double end = live.ClockTime;
                TriggerKey(viewer, reverse, KeyEventType.KeyPressed);
                SteamLocomotiveSaveState last = await ReadGearingAsync(live).ConfigureAwait(false);
                Assert.AreEqual(SteamGearPosition.Low, last.SteamGearPosition);
                Assert.AreEqual(9f, last.Gearing.GearRatio);
                string path = Path.Combine(directory.FullName, "gear-B" + FileNameExtensions.ReplayFile);
                await live.Log.CaptureReplaySave(path, end).PublishAsync(token).ConfigureAwait(false);

                Simulation fromOrigin = await RestoreSteamAsync(live, baseline, token).ConfigureAwait(false);
                await fromOrigin.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                fromOrigin.Log.PrepareManualReplay(0);
                fromOrigin.Log.BeginReplay(false, 0);
                fromOrigin.Update(0);
                await AssertGearingAsync(first, fromOrigin).ConfigureAwait(false);
                fromOrigin.Update(end - origin);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromOrigin.Log.Status);
                await AssertGearingAsync(last, fromOrigin).ConfigureAwait(false);

                Simulation fromSave = await RestoreSteamAsync(live, checkpoint, token).ConfigureAwait(false);
                await AssertGearingAsync(first, fromSave).ConfigureAwait(false);
                await fromSave.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                int start = fromSave.Log.FindReplayCheckpoint(marker => marker.FileStem == "gear-A");
                Assert.IsGreaterThanOrEqualTo(0, start);
                fromSave.Log.PrepareManualReplay(start + 1);
                Assert.HasCount(2, fromSave.PendingReplayEntries);
                fromSave.Log.BeginReplay(false, 0);
                fromSave.Update(end - origin);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromSave.Log.Status);
                await AssertGearingAsync(last, fromSave).ConfigureAwait(false);
            }
            finally
            {
                steamViewer.UnregisterUserCommandHandling();
                directory.Delete(recursive: true);
            }

            static async Task<SteamLocomotiveSaveState> ReadGearingAsync(Simulation simulator) =>
                (await simulator.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;

            static async Task AssertGearingAsync(SteamLocomotiveSaveState expected, Simulation simulator)
            {
                SteamLocomotiveSaveState actual = await ReadGearingAsync(simulator).ConfigureAwait(false);
                Assert.AreEqual(expected.SteamGearPosition, actual.SteamGearPosition);
                Assert.AreEqual(expected.Gearing.GearRatio, actual.Gearing.GearRatio);
                Assert.AreEqual(expected.Gearing.MotiveForceGearRatio, actual.Gearing.MotiveForceGearRatio);
                Assert.AreEqual(expected.Gearing.MaxSpeedMpH, actual.Gearing.MaxSpeedMpH);
                Assert.AreEqual(expected.Gearing.DisplayMaxSpeedMpH, actual.Gearing.DisplayMaxSpeedMpH);
                Assert.AreEqual(expected.Gearing.MaxTractiveEffortLbf, actual.Gearing.MaxTractiveEffortLbf);
                Assert.AreEqual(expected.Gearing.MaxIndicatedHorsePower, actual.Gearing.MaxIndicatedHorsePower);
                Assert.AreEqual(expected.Gearing.BoilerLimited, actual.Gearing.BoilerLimited);
                Assert.AreEqual(expected.Gearing.DavisA, actual.Gearing.DavisA);
                Assert.AreEqual(expected.Gearing.EngagedDavisA, actual.Gearing.EngagedDavisA);
                Assert.AreEqual(expected.Gearing.NeutralDavisA, actual.Gearing.NeutralDavisA);
                Assert.AreEqual(expected.Gearing.MaxBoilerOutputHorsePower, actual.Gearing.MaxBoilerOutputHorsePower);
                Assert.AreEqual(expected.Gearing.ConfiguredMaxIndicatedHorsePower, actual.Gearing.ConfiguredMaxIndicatedHorsePower);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task SteamGearClaimsReplayOnlyWithClosedRestoredRegulatorAsync(bool regulatorOpen)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamGearClaimsReplayOnlyWithClosedRestoredRegulatorAsync), [regulatorOpen], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Geared, token).ConfigureAwait(false);
            if (regulatorOpen)
                live.PlayerLocomotive.ThrottleController.SetValue(0.5f);
            byte[] snapshot = MemoryPackSerializer.Serialize(await live.Snapshot().ConfigureAwait(false));
            Simulation restored = await RestoreSteamAsync(live, snapshot, token).ConfigureAwait(false);
            MSTSSteamLocomotiveViewer steamViewer = CreateSteamViewer(restored, out Viewer viewer);
            steamViewer.RegisterUserCommandHandling();
            try
            {
                Assert.AreEqual(regulatorOpen ? 0.5f : 0f, restored.PlayerLocomotive.ThrottleController.CurrentValue);
                IReplayEntry suffix = BeginQueuedReplay(restored);
                TriggerKey(viewer, UserCommand.ControlGearUp, KeyEventType.KeyPressed);
                SteamLocomotiveSaveState steam = (await restored.PlayerLocomotive.Snapshot().ConfigureAwait(false)).LocomotiveSaveState.SteamLocomotiveSaveState;
                Assert.AreEqual(regulatorOpen ? SteamGearPosition.Low : SteamGearPosition.High, steam.SteamGearPosition);
                Assert.AreEqual(regulatorOpen, restored.Log.ReplayOwnsInput);
                if (regulatorOpen)
                {
                    Assert.AreSame(suffix, restored.PendingReplayEntries[0]);
                    Assert.IsEmpty(restored.Log.ReplayHistory);
                }
                else
                {
                    Assert.IsEmpty(restored.PendingReplayEntries);
                    Assert.HasCount(1, restored.Log.ReplayHistory);
                }
            }
            finally
            {
                steamViewer.UnregisterUserCommandHandling();
            }
        }

        [TestMethod]
        public async Task SteamHandlesReplayFromOriginAndFreshCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamHandlesReplayFromOriginAndFreshCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            MSTSSteamLocomotive steam = Assert.IsInstanceOfType<MSTSSteamLocomotive>(live.PlayerLocomotive);
            MSTSSteamLocomotiveViewer steamViewer = CreateSteamViewer(live, out Viewer viewer);
            byte[] baseline = MemoryPackSerializer.Serialize(await live.Snapshot().ConfigureAwait(false));
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-handles-");
            steamViewer.RegisterUserCommandHandling();
            try
            {
                double origin = live.ClockTime;
                TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(100f));
                Assert.AreEqual(steam.CutoffController.MaximumValue, steam.CutoffController.CurrentValue);
                TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(-100f));
                Assert.AreEqual(steam.CutoffController.MinimumValue, steam.CutoffController.CurrentValue);
                Assert.HasCount(2, live.Log.ReplayHistory);
                steam.SetCutoffValue(-0.375f);
                steam.SetFireboxDoorValue(0.75f);
                Assert.AreEqual(-0.375f, steam.CutoffController.CurrentValue);
                byte[] checkpoint = MemoryPackSerializer.Serialize(await live.Snapshot().ConfigureAwait(false));
                string path = Path.Combine(directory.FullName, "handles-A" + FileNameExtensions.ReplayFile);
                await live.Log.CaptureReplaySave(path, origin).PublishAsync(token).ConfigureAwait(false);

                live.Update(1);
                double start = live.ClockTime;
                TriggerKey(viewer, UserCommand.ControlFireboxClose, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlDamperIncrease, KeyEventType.KeyPressed);
                Assert.AreEqual(-1f, steam.FireboxDoorController.UpdateValue);
                Assert.AreEqual(0f, steam.BlowerController.UpdateValue);
                Assert.AreEqual(1f, steam.DamperController.UpdateValue);
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(path, start));

                live.Update(1);
                double end = live.ClockTime;
                TriggerKey(viewer, UserCommand.ControlFireboxClose, KeyEventType.KeyReleased);
                TriggerKey(viewer, UserCommand.ControlDamperIncrease, KeyEventType.KeyReleased);
                Assert.AreEqual(0f, steam.FireboxDoorController.UpdateValue);
                Assert.AreEqual(0f, steam.DamperController.UpdateValue);
                Assert.IsLessThan(0.75f, steam.FireboxDoorController.CurrentValue);
                path = Path.Combine(directory.FullName, "handles-B" + FileNameExtensions.ReplayFile);
                await live.Log.CaptureReplaySave(path, end).PublishAsync(token).ConfigureAwait(false);

                foreach (bool fromSave in new[] { false, true })
                {
                    Simulation replay = await RestoreSteamAsync(live, fromSave ? checkpoint : baseline, token).ConfigureAwait(false);
                    MSTSSteamLocomotive replaySteam = Assert.IsInstanceOfType<MSTSSteamLocomotive>(replay.PlayerLocomotive);
                    await replay.Log.LoadReplayHistoryAsync(path, end, token).ConfigureAwait(false);
                    int index = fromSave ? replay.Log.FindReplayCheckpoint(marker => marker.FileStem == "handles-A") + 1 : 0;
                    if (fromSave)
                        Assert.IsGreaterThan(0, index);
                    replay.Log.PrepareManualReplay(index);
                    replay.Log.BeginReplay(false, 0);
                    replay.Update(0);
                    Assert.AreEqual(-0.375f, replaySteam.CutoffController.CurrentValue);
                    replay.Update(start - origin);
                    Assert.AreEqual(-1f, replaySteam.FireboxDoorController.UpdateValue);
                    Assert.AreEqual(1f, replaySteam.DamperController.UpdateValue);
                    replay.Update(end - start);
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Log.Status);
                    Assert.AreEqual(0f, replaySteam.FireboxDoorController.UpdateValue);
                    Assert.AreEqual(0f, replaySteam.DamperController.UpdateValue);
                    Assert.AreEqual(steam.FireboxDoorController.CurrentValue, replaySteam.FireboxDoorController.CurrentValue);
                    Assert.AreEqual(steam.DamperController.CurrentValue, replaySteam.DamperController.CurrentValue);
                }
            }
            finally
            {
                steamViewer.UnregisterUserCommandHandling();
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task SteamHandleTakeoverReleasesOverlappingReplayMotionAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamHandleTakeoverReleasesOverlappingReplayMotionAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateSteamExploreAsync(SteamEngineType.Compound, TestContext.CancellationToken).ConfigureAwait(false);
            MSTSSteamLocomotive steam = Assert.IsInstanceOfType<MSTSSteamLocomotive>(simulator.PlayerLocomotive);
            foreach (SteamHandleControl control in new[] { SteamHandleControl.Blower, SteamHandleControl.Damper })
            {
                simulator.PendingReplayEntries.Add(new ReplayEntry<SteamHandleRequest>(simulator.ClockTime,
                    new SteamHandleRequest { Control = control, Action = SteamHandleAction.Increase, Value = null }));
            }
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0);
            Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            Assert.AreEqual(1f, steam.BlowerController.UpdateValue);
            Assert.AreEqual(1f, steam.DamperController.UpdateValue);

            MSTSSteamLocomotiveViewer steamViewer = CreateSteamViewer(simulator, out Viewer viewer);
            steamViewer.RegisterUserCommandHandling();
            try
            {
                Assert.IsFalse(steam.SmallEjectorControllerFitted);
                TriggerKey(viewer, UserCommand.ControlSmallEjectorIncrease, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlFireboxClose, KeyEventType.KeyReleased);
                TriggerKey(viewer, UserCommand.ControlDamperIncrease, KeyEventType.KeyReleased);
                Assert.IsTrue(simulator.Log.ReplayOwnsInput);
                Assert.AreEqual(1f, steam.BlowerController.UpdateValue);
                Assert.AreEqual(1f, steam.DamperController.UpdateValue);
                Assert.AreEqual(0f, steam.SmallEjectorController.UpdateValue);
            }
            finally
            {
                steamViewer.UnregisterUserCommandHandling();
            }

            steam.SetCutoffValue(-0.25f);

            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.AreEqual(0f, steam.BlowerController.UpdateValue);
            Assert.AreEqual(0f, steam.DamperController.UpdateValue);
            Assert.AreEqual(-0.25f, steam.CutoffController.CurrentValue);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("unused" + FileNameExtensions.ReplayFile, simulator.ClockTime));
        }

        [TestMethod]
        public async Task SteamHandleNaturalCompletionDoesNotOwnNextLiveHoldAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamHandleNaturalCompletionDoesNotOwnNextLiveHoldAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateSteamExploreAsync(SteamEngineType.Compound, TestContext.CancellationToken).ConfigureAwait(false);
            MSTSSteamLocomotive steam = Assert.IsInstanceOfType<MSTSSteamLocomotive>(simulator.PlayerLocomotive);
            simulator.PendingReplayEntries.Add(new ReplayEntry<SteamHandleRequest>(simulator.ClockTime,
                new SteamHandleRequest { Control = SteamHandleControl.Damper, Action = SteamHandleAction.Increase, Value = 0f }));
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            simulator.Update(1);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);

            steam.StartDamperIncrease();
            Assert.AreEqual(1f, steam.DamperController.UpdateValue);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            steam.StopDamperIncrease();
            Assert.AreEqual(0f, steam.DamperController.UpdateValue);
            Assert.IsNotNull(simulator.Log.CaptureReplaySave("unused" + FileNameExtensions.ReplayFile, simulator.ClockTime));
        }

        private static MSTSSteamLocomotiveViewer CreateSteamViewer(Simulation simulator, out Viewer viewer)
        {
            CreateRefillViewer(simulator, out viewer);
            MSTSSteamLocomotiveViewer steamViewer = (MSTSSteamLocomotiveViewer)RuntimeHelpers.GetUninitializedObject(typeof(MSTSSteamLocomotiveViewer));
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(MSTSLocomotiveViewer).GetField("locomotive", fields).SetValue(steamViewer, simulator.PlayerLocomotive);
            typeof(TrainCarViewer).GetField("<Car>k__BackingField", fields).SetValue(steamViewer, simulator.PlayerLocomotive);
            return steamViewer;
        }

        private static async Task<Simulation> RestoreSteamAsync(Simulation simulator, byte[] snapshot, CancellationToken token)
        {
            Simulation restored = await Simulation.CreateAsync(simulator.UserSettings, simulator.RouteModel, token).ConfigureAwait(false);
            restored.BeforeRestore(simulator.PathName, simulator.InitialLocation);
            await restored.Restore(MemoryPackSerializer.Deserialize<SimulatorSaveState>(snapshot)).ConfigureAwait(false);
            restored.PlayerLocomotive = (MSTSLocomotive)restored.OriginalPlayerTrain.Cars[0];
            restored.GamePaused = false;
            return restored;
        }
    }
}