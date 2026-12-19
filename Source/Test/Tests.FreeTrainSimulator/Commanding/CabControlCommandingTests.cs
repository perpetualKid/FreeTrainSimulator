using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Online;
using FreeTrainSimulator.Online.Operations;

using GetText;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Multiplayer.Messaging;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class CabControlCommandingTests
    {
        public TestContext TestContext { get; set; }

        private static readonly int[] expected = new[] { 1, 3, 4, 6, 2, 8 };

        [TestMethod]
        public void FastVacuumExhausterAppliesToFittedLocomotivesAcrossTheTrain()
        {
            if (InvokeNativeCaseInIsolation(nameof(FastVacuumExhausterAppliesToFittedLocomotivesAcrossTheTrain), []))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSElectricLocomotive electric = (MSTSElectricLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSElectricLocomotive));
                SetField(electric, typeof(TrainCar), "<Train>k__BackingField", fixture.Train);
                electric.FastVacuumExhausterFitted = true;
                fixture.Train.Cars.Insert(0, electric);
                fixture.Simulator.PlayerLocomotive = electric;
                fixture.Locomotives[0].FastVacuumExhausterFitted = true;

                CommandLog log = new CommandLog(fixture.Simulator);
                log.SetVacuumExhauster(true);
                log.SetVacuumExhauster(true);
                Assert.IsTrue(electric.VacuumExhausterPressed);
                Assert.IsTrue(fixture.Locomotives[0].VacuumExhausterPressed);
                Assert.IsFalse(fixture.Locomotives[1].VacuumExhausterPressed);
                Assert.AreSequenceEqual(new[] { TrainEvent.VacuumExhausterOn }, fixture.SoundEvents[0]);
                log.SetVacuumExhauster(false);
                Assert.IsFalse(electric.VacuumExhausterPressed);
                Assert.IsFalse(fixture.Locomotives[0].VacuumExhausterPressed);
                Assert.AreSequenceEqual(new[] { TrainEvent.VacuumExhausterOn, TrainEvent.VacuumExhausterOff }, fixture.SoundEvents[0]);
            });
        }

        [TestMethod]
        public void BrokenWaterScoopStillMovesButCannotRefill()
        {
            if (InvokeNativeCaseInIsolation(nameof(BrokenWaterScoopStillMovesButCannotRefill), []))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSLocomotive locomotive = fixture.Locomotives[0];
                locomotive.HasWaterScoop = true;
                locomotive.ScoopIsBroken = true;
                SetField(locomotive, typeof(MSTSLocomotive), "<WaterController>k__BackingField", new MSTSNotchController(0, 1, 0.01f));
                SetField(fixture.Train, typeof(Train), "<PresentPosition>k__BackingField", new EnumArray<TrackCircuitPosition, Direction>(() => new TrackCircuitPosition()));
                CommandLog log = new CommandLog(fixture.Simulator);
                log.ToggleWaterScoop();
                Assert.IsTrue(locomotive.WaterScoopDown);
                Assert.IsTrue(locomotive.IsWaterScoopDown);
                locomotive.RefillingFromTrough = true;
                locomotive.UpdateWaterTroughRefill(0.125, 10);
                Assert.IsFalse(locomotive.RefillingFromTrough);
                log.ToggleWaterScoop();
                Assert.IsFalse(locomotive.WaterScoopDown);
                Assert.IsFalse(locomotive.IsWaterScoopDown);
                Assert.IsTrue(locomotive.ScoopIsBroken);
                Assert.AreSequenceEqual(new[] { TrainEvent.WaterScoopRaiseLower, TrainEvent.WaterScoopRaiseLower }, fixture.SoundEvents[0]);
            });
        }

        [TestMethod]
        [DataRow(HeadlightAction.Increase, HeadLightState.HeadlightOff, false, HeadLightState.HeadlightDimmed, true)]
        [DataRow(HeadlightAction.Increase, HeadLightState.HeadlightOff, true, HeadLightState.HeadlightOff, false)]
        [DataRow(HeadlightAction.Decrease, HeadLightState.HeadlightDimmed, true, HeadLightState.HeadlightDimmed, false)]
        [DataRow(HeadlightAction.Increase, HeadLightState.HeadlightDimmed, true, HeadLightState.HeadlightOn, true)]
        [DataRow(HeadlightAction.Decrease, HeadLightState.HeadlightOn, true, HeadLightState.HeadlightDimmed, true)]
        [DataRow(HeadlightAction.Decrease, HeadLightState.HeadlightDimmed, false, HeadLightState.HeadlightOff, true)]
        [DataRow(HeadlightAction.Increase, HeadLightState.HeadlightOn, false, HeadLightState.HeadlightOn, false)]
        [DataRow(HeadlightAction.RailDriverSwitch, HeadLightState.HeadlightOff, true, HeadLightState.HeadlightOff, false)]
        [DataRow(HeadlightAction.RailDriverSwitch, HeadLightState.HeadlightDimmed, true, HeadLightState.HeadlightDimmed, false)]
        [DataRow(HeadlightAction.RailDriverSwitch, HeadLightState.HeadlightOn, true, HeadLightState.HeadlightDimmed, false)]
        public void HeadlightRequestsPreserveNativeSwitchRules(HeadlightAction action, HeadLightState initial, bool masterKeyControl, HeadLightState expectedState, bool expectConfirmation)
        {
            if (InvokeNativeCaseInIsolation(nameof(HeadlightRequestsPreserveNativeSwitchRules), new object[] { action, initial, masterKeyControl, expectedState, expectConfirmation }))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSSteamLocomotive locomotive = (MSTSSteamLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSSteamLocomotive));
                SteamPowerSupply supply = new SteamPowerSupply(locomotive);
                SetField(locomotive, typeof(TrainCar), "<PowerSupply>k__BackingField", supply);
                supply.MasterKey.HeadlightControl = masterKeyControl;
                fixture.Simulator.PlayerLocomotive = locomotive;
                fixture.Simulator.ClockTime = 12;
                locomotive.Headlight = initial;
                List<TrainEvent> sounds = new List<TrainEvent>();
                locomotive.OnCarSound += (_, args) => sounds.Add(args.SoundEvent);
                TrainEvent[] expectedSounds = action == HeadlightAction.RailDriverSwitch
                    ? new[] { expectedState == HeadLightState.HeadlightOff ? TrainEvent.HeadlightOff : TrainEvent.HeadlightDim, TrainEvent.LightSwitchToggle }
                    : new[] { TrainEvent.LightSwitchToggle };
                CommandLog log = new CommandLog(fixture.Simulator) { PauseState = ReplayPauseState.Done };
                log.ChangeHeadlight(action);
                AssertHeadlightState();

                DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-headlight-replay-");
                try
                {
                    string path = Path.Combine(directory.FullName, "headlight" + FileNameExtensions.ReplayFile);
                    log.CaptureReplaySave(path, 12).Publish();
                    locomotive.Headlight = initial;
                    sounds.Clear();
                    fixture.Confirmations.Clear();
                    log.LoadReplayHistory(path, 12);
                    Assert.AreEqual(initial, locomotive.Headlight);
                    Assert.IsEmpty(sounds);
                    Assert.IsEmpty(fixture.Confirmations);
                    ReplayEntry<HeadlightRequest> entry = Assert.IsInstanceOfType<ReplayEntry<HeadlightRequest>>(log.ReplayHistory[0]);
                    Assert.AreEqual(action, entry.Payload.Action);
                    log.Update(new ReplayEntryBuffer { entry });
                    AssertHeadlightState();
                }
                finally
                {
                    directory.Delete(recursive: true);
                }

                void AssertHeadlightState()
                {
                    Assert.AreEqual(expectedState, locomotive.Headlight);
                    Assert.AreSequenceEqual(expectedSounds, sounds);
                    Assert.HasCount(expectConfirmation ? 1 : 0, fixture.Confirmations);
                    if (expectConfirmation)
                    {
                        string setting = expectedState switch
                        {
                            HeadLightState.HeadlightOff => "off",
                            HeadLightState.HeadlightDimmed => "dim",
                            _ => "bright",
                        };
                        Assert.AreEqual($"{CabControl.Headlight}/{ConfirmLevel.None}", fixture.Confirmations[0].Key);
                        Assert.AreEqual($"{Simulation.Catalog.GetString("Headlight")}: {Simulation.Catalog.GetString(setting)}", fixture.Confirmations[0].Text);
                    }
                }
            });
        }

        [TestMethod]
        public void OdometerResetRecordsPressAndReleaseWithoutResettingOnRelease()
        {
            if (InvokeNativeCaseInIsolation(nameof(OdometerResetRecordsPressAndReleaseWithoutResettingOnRelease), Array.Empty<object>()))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSLocomotive locomotive = fixture.Locomotives[0];
                SetField(locomotive, typeof(MSTSLocomotive), "odometerCountingUp", true);
                SetField(locomotive, typeof(MSTSLocomotive), "odometerCountingForwards", true);
                SetField(fixture.Simulator, typeof(Simulation), "<PendingReplayEntries>k__BackingField", new ReplayEntryBuffer());
                CommandLog log = new CommandLog(fixture.Simulator) { PauseState = ReplayPauseState.Done };
                DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-odometer-replay-");
                try
                {
                    string checkpoint = Path.Combine(directory.FullName, "settled" + FileNameExtensions.ReplayFile);
                    string target = Path.Combine(directory.FullName, "target" + FileNameExtensions.ReplayFile);
                    PropertyInfo distance = typeof(Train).GetProperty(nameof(Train.DistanceTravelledM));
                    distance.SetValue(fixture.Train, 60f);
                    fixture.Simulator.ClockTime = 12;
                    log.SetOdometerResetButton(true);
                    Assert.IsTrue(locomotive.OdometerResetButtonPressed);
                    Assert.AreEqual(0f, locomotive.OdometerM);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(checkpoint, 12));
                    Assert.HasCount(1, log.ReplayHistory, "A held reset must not create a checkpoint marker.");

                    distance.SetValue(fixture.Train, 75f);
                    fixture.Simulator.ClockTime = 13;
                    log.SetOdometerResetButton(false);
                    Assert.IsFalse(locomotive.OdometerResetButtonPressed);
                    Assert.AreEqual(15f, locomotive.OdometerM);
                    Assert.HasCount(1, fixture.Confirmations);
                    log.CaptureReplaySave(checkpoint, 13).Publish();
                    distance.SetValue(fixture.Train, 90f);
                    fixture.Simulator.ClockTime = 14;
                    log.CaptureReplaySave(target, 14).Publish();

                    log.LoadReplayHistory(target, 14);
                    Assert.AreEqual(OdometerResetEdge.Press, Assert.IsInstanceOfType<ReplayEntry<OdometerResetRequest>>(log.ReplayHistory[0]).Payload.Edge);
                    Assert.AreEqual(OdometerResetEdge.Release, Assert.IsInstanceOfType<ReplayEntry<OdometerResetRequest>>(log.ReplayHistory[1]).Payload.Edge);
                    fixture.Confirmations.Clear();
                    int index = log.FindReplayCheckpoint(marker => marker.FileStem == "settled");
                    Assert.AreEqual(2, index);
                    log.PrepareManualReplay(index + 1);
                    Assert.HasCount(1, fixture.Simulator.PendingReplayEntries);
                    log.Update(fixture.Simulator.PendingReplayEntries);
                    Assert.AreEqual(30f, locomotive.OdometerM);
                    Assert.IsEmpty(fixture.Confirmations);

                    log.PrepareManualReplay(0);
                    fixture.Simulator.ClockTime = 12;
                    distance.SetValue(fixture.Train, 100f);
                    log.Update(fixture.Simulator.PendingReplayEntries);
                    Assert.IsTrue(locomotive.OdometerResetButtonPressed);
                    Assert.AreEqual(0f, locomotive.OdometerM, "A press uses the replay train's distance, not the live distance.");
                    fixture.Simulator.ClockTime = 14;
                    distance.SetValue(fixture.Train, 118f);
                    log.Update(fixture.Simulator.PendingReplayEntries);
                    Assert.IsFalse(locomotive.OdometerResetButtonPressed);
                    Assert.AreEqual(18f, locomotive.OdometerM);
                    Assert.HasCount(1, fixture.Confirmations);

                    log.PrepareManualReplay(0);
                    fixture.Simulator.ClockTime = 12;
                    log.Update(fixture.Simulator.PendingReplayEntries);
                    Assert.IsTrue(locomotive.OdometerResetButtonPressed);
                    fixture.Simulator.ClockTime = 12.5;
                    distance.SetValue(fixture.Train, 121f);
                    log.TakeOverReplay();
                    Assert.IsFalse(locomotive.OdometerResetButtonPressed);
                    Assert.IsEmpty(fixture.Simulator.PendingReplayEntries);
                    Assert.AreEqual(3f, locomotive.OdometerM);
                    Assert.HasCount(2, fixture.Confirmations, "Takeover releases the button without another reset confirmation.");
                    log.CaptureReplaySave(target, 12.5).Publish();
                    log.LoadReplayHistory(target, 12.5);
                    Assert.HasCount(3, log.ReplayHistory);
                    ReplayEntry<OdometerResetRequest> release = Assert.IsInstanceOfType<ReplayEntry<OdometerResetRequest>>(log.ReplayHistory[1]);
                    Assert.AreEqual(OdometerResetEdge.Release, release.Payload.Edge);
                    Assert.AreEqual(12.5, release.ClockTime);
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
            });
        }

        [TestMethod]
        public async Task MasterKeyAndOdometerReplayRestoreCheckpointAndApplyOnlyTheSuffix()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(CabControlCommandingTests), nameof(MasterKeyAndOdometerReplayRestoreCheckpointAndApplyOnlyTheSuffix), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            await WithNativeFixtureAsync(async fixture =>
            {
                MSTSSteamLocomotive locomotive = (MSTSSteamLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSSteamLocomotive));
                SetField(locomotive, typeof(TrainCar), "<Train>k__BackingField", fixture.Train);
                fixture.Simulator.PlayerLocomotive = locomotive;
                SteamPowerSupply supply = new SteamPowerSupply(locomotive);
                SetField(locomotive, typeof(TrainCar), "<PowerSupply>k__BackingField", supply);
                SetField(fixture.Simulator, typeof(Simulation), "<PendingReplayEntries>k__BackingField", new ReplayEntryBuffer());
                TestMasterKey key = new TestMasterKey(locomotive);
                SetField(supply, typeof(SteamPowerSupply), "<MasterKey>k__BackingField", key);
                List<TrainEvent> sounds = new List<TrainEvent>();
                locomotive.OnCarSound += (_, args) => sounds.Add(args.SoundEvent);
                CommandLog log = new CommandLog(fixture.Simulator) { PauseState = ReplayPauseState.Done };

                DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-key-replay-");
                try
                {
                    string first = Path.Combine(directory.FullName, "earlier" + FileNameExtensions.ReplayFile);
                    string last = Path.Combine(directory.FullName, "later" + FileNameExtensions.ReplayFile);
                    fixture.Simulator.ClockTime = 12;
                    log.SetMasterKey(true);
                    Assert.IsTrue(key.CommandSwitch);
                    Assert.IsFalse(key.On, "The request must not bypass the native power update.");
                    key.Update(0);
                    Assert.IsTrue(key.On);
                    PowerSupplySaveState checkpoint = await supply.Snapshot().ConfigureAwait(false);
                    FieldInfo countingUp = typeof(MSTSLocomotive).GetField("odometerCountingUp", BindingFlags.Instance | BindingFlags.NonPublic);
                    bool checkpointDirection = (bool)countingUp.GetValue(locomotive);
                    log.CaptureReplaySave(first, 12).Publish();

                    fixture.Simulator.ClockTime = 13;
                    log.ToggleOdometerDirection();
                    Assert.AreEqual(!checkpointDirection, (bool)countingUp.GetValue(locomotive));
                    Assert.HasCount(1, fixture.Confirmations);
                    Assert.AreSequenceEqual(new[] { TrainEvent.MasterKeyOn }, sounds);
                    log.CaptureReplaySave(last, 13).Publish();
                    await supply.Restore(checkpoint).ConfigureAwait(false);
                    countingUp.SetValue(locomotive, checkpointDirection);
                    sounds.Clear();
                    fixture.Confirmations.Clear();

                    log.LoadReplayHistory(last, 13);
                    Assert.IsTrue(key.CommandSwitch);
                    Assert.IsTrue(key.On);
                    Assert.IsEmpty(sounds);
                    Assert.IsEmpty(fixture.Confirmations);
                    Assert.AreEqual(checkpointDirection, (bool)countingUp.GetValue(locomotive));
                    Assert.IsTrue(Assert.IsInstanceOfType<ReplayEntry<MasterKeyRequest>>(log.ReplayHistory[0]).Payload.Enabled);
                    int index = log.FindReplayCheckpoint(marker => marker.FileStem == "earlier");
                    Assert.AreEqual(1, index);
                    ReplayEntry<OdometerDirectionRequest> direction = Assert.IsInstanceOfType<ReplayEntry<OdometerDirectionRequest>>(log.ReplayHistory[index + 1]);
                    Assert.AreEqual(!checkpointDirection, direction.Payload.CountingUp);
                    log.PrepareManualReplay(index + 1);
                    log.Update(fixture.Simulator.PendingReplayEntries);
                    Assert.IsEmpty(fixture.Simulator.PendingReplayEntries);
                    Assert.AreEqual(!checkpointDirection, (bool)countingUp.GetValue(locomotive));
                    Assert.IsTrue(key.CommandSwitch);
                    Assert.IsTrue(key.On);
                    Assert.IsEmpty(sounds, "Replay from the checkpoint must not reapply the master-key request.");
                    Assert.HasCount(1, fixture.Confirmations);

                    log.Update(new ReplayEntryBuffer { direction });
                    Assert.AreEqual(direction.Payload.CountingUp, (bool)countingUp.GetValue(locomotive), "Playback must set the requested direction, not toggle it.");

                    // Play the origin request once against a key that is off.
                    await supply.Restore(new PowerSupplySaveState
                    {
                        BatterySwitchState = checkpoint.BatterySwitchState,
                        MasterKeyState = new CommandSwitchSaveState(),
                    }).ConfigureAwait(false);
                    log.Update(new ReplayEntryBuffer { log.ReplayHistory[0] });
                    Assert.IsTrue(key.CommandSwitch);
                    Assert.IsFalse(key.On);
                    Assert.AreSequenceEqual(new[] { TrainEvent.MasterKeyOn }, sounds);

                    key.Update(0);
                    log.SetMasterKey(false);
                    key.Update(0);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(last, 13));
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
            }).ConfigureAwait(false);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void ToggleWipersPreservesNativeStateSoundAndRepeatedPlayerConfirmation(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(ToggleWipersPreservesNativeStateSoundAndRepeatedPlayerConfirmation), new object[] { enabled }))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSLocomotive locomotive = fixture.Locomotives[0];
                locomotive.Wiper = !enabled;

                locomotive.ToggleWipers(enabled);
                locomotive.ToggleWipers(enabled);

                Assert.AreEqual(enabled, locomotive.Wiper);
                AssertWiperSounds(fixture.SoundEvents[0], enabled, 2);
                Assert.IsEmpty(fixture.SoundEvents[1]);
                Assert.IsEmpty(fixture.SoundEvents[2]);
                AssertWiperConfirmations(fixture, enabled, 2);
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void CabSwitchesRoundTripWithoutApplyingUntilReplayDispatch(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(CabSwitchesRoundTripWithoutApplyingUntilReplayDispatch), new object[] { enabled }))
                return;

            WithNativeFixture(fixture =>
            {
                MSTSLocomotive locomotive = fixture.Locomotives[0];
                locomotive.Wiper = !enabled;
                locomotive.CabLightOn = !enabled;
                if (enabled)
                    locomotive.GenericItem2Toggle();
                else
                    locomotive.GenericItem1Toggle();
                fixture.SoundEvents[0].Clear();
                fixture.Simulator.ClockTime = 12;
                CommandLog log = new CommandLog(fixture.Simulator) { PauseState = ReplayPauseState.Done };
                TrainEvent[] expectedSounds = new[]
                {
                    enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff,
                    TrainEvent.CabLightSwitchToggle,
                    enabled ? TrainEvent.GenericItem1On : TrainEvent.GenericItem1Off,
                    enabled ? TrainEvent.GenericItem2Off : TrainEvent.GenericItem2On,
                };

                log.SetWiperState(enabled);
                log.ToggleCabLight();
                log.ToggleGenericCabItem(GenericCabItem.Item1);
                log.ToggleGenericCabItem(GenericCabItem.Item2);

                Assert.AreEqual(enabled, locomotive.Wiper);
                Assert.AreEqual(enabled, locomotive.CabLightOn);
                Assert.AreEqual(enabled, locomotive.GenericItem1);
                Assert.AreEqual(!enabled, locomotive.GenericItem2);
                Assert.HasCount(4, log.ReplayHistory);
                Assert.AreSequenceEqual(expectedSounds, fixture.SoundEvents[0]);
                AssertCabSwitchConfirmations(fixture, enabled);

                DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cab-switches-");
                string path = Path.Combine(directory.FullName, "switches" + FileNameExtensions.ReplayFile);
                try
                {
                    log.CaptureReplaySave(path, 12).PublishAsync(TestContext.CancellationToken).GetAwaiter().GetResult();
                    locomotive.Wiper = !enabled;
                    locomotive.CabLightOn = !enabled;
                    locomotive.GenericItem1Toggle();
                    locomotive.GenericItem2Toggle();
                    fixture.SoundEvents[0].Clear();
                    fixture.Confirmations.Clear();

                    log.LoadReplayHistory(path, 12);

                    Assert.AreEqual(!enabled, locomotive.Wiper);
                    Assert.AreEqual(!enabled, locomotive.CabLightOn);
                    Assert.AreEqual(!enabled, locomotive.GenericItem1);
                    Assert.AreEqual(enabled, locomotive.GenericItem2);
                    AssertNoDispatch(fixture);
                    Assert.HasCount(5, log.ReplayHistory);
                    ReplayEntry<WiperState> wiper = Assert.IsInstanceOfType<ReplayEntry<WiperState>>(log.ReplayHistory[0]);
                    ReplayEntry<CabLightState> light = Assert.IsInstanceOfType<ReplayEntry<CabLightState>>(log.ReplayHistory[1]);
                    Assert.AreEqual(enabled, wiper.Payload.Enabled);
                    Assert.AreEqual(enabled, light.Payload.Enabled);
                    Assert.AreEqual(12d, wiper.ClockTime);
                    Assert.AreEqual(12d, light.ClockTime);
                    ReplayEntry<GenericCabItemState> first = Assert.IsInstanceOfType<ReplayEntry<GenericCabItemState>>(log.ReplayHistory[2]);
                    ReplayEntry<GenericCabItemState> second = Assert.IsInstanceOfType<ReplayEntry<GenericCabItemState>>(log.ReplayHistory[3]);
                    Assert.AreEqual(GenericCabItem.Item1, first.Payload.Item);
                    Assert.AreEqual(GenericCabItem.Item2, second.Payload.Item);
                    Assert.AreEqual(enabled, first.Payload.Enabled);
                    Assert.AreEqual(!enabled, second.Payload.Enabled);
                    Assert.AreEqual(12d, first.ClockTime);
                    Assert.AreEqual(12d, second.ClockTime);

                    // Replay requests a state even when the light and first item already match it.
                    locomotive.CabLightOn = enabled;
                    locomotive.GenericItem1Toggle();
                    fixture.SoundEvents[0].Clear();
                    ReplayEntryBuffer replay = new ReplayEntryBuffer { wiper, light, first, second, log.ReplayHistory[4] };
                    log.ReplayHistory.Clear();
                    log.Update(replay);

                    Assert.IsEmpty(replay);
                    Assert.HasCount(5, log.ReplayHistory);
                    Assert.AreSame(wiper, log.ReplayHistory[0]);
                    Assert.AreSame(light, log.ReplayHistory[1]);
                    Assert.AreEqual(enabled, locomotive.Wiper);
                    Assert.AreEqual(enabled, locomotive.CabLightOn);
                    Assert.AreEqual(enabled, locomotive.GenericItem1);
                    Assert.AreEqual(!enabled, locomotive.GenericItem2);
                    Assert.AreSequenceEqual(expectedSounds, fixture.SoundEvents[0]);
                    AssertCabSwitchConfirmations(fixture, enabled);
                    Assert.IsEmpty(fixture.SoundEvents[1]);
                    Assert.IsEmpty(fixture.SoundEvents[2]);
                }
                finally
                {
                    File.Delete(path);
                    directory.Delete();
                }
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void NativeCarDispatchesRepeatedWiperEventsToAWagon(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(NativeCarDispatchesRepeatedWiperEventsToAWagon), new object[] { enabled }))
                return;

            WithNativeFixture(fixture =>
            {
                fixture.Wagon.ApplyWiperState(enabled);
                fixture.Wagon.ApplyWiperState(enabled);

                AssertWiperSounds(fixture.SoundEvents[2], enabled, 2);
                Assert.IsEmpty(fixture.SoundEvents[0]);
                Assert.IsEmpty(fixture.SoundEvents[1]);
                Assert.IsEmpty(fixture.Confirmations);
            });
        }

        [TestMethod]
        [DataRow(false, 0)]
        [DataRow(true, 0)]
        [DataRow(false, 1)]
        [DataRow(true, 1)]
        [DataRow(false, 2)]
        [DataRow(true, 2)]
        [DataRow(false, -1)]
        [DataRow(true, -1)]
        [DataRow(false, int.MinValue)]
        [DataRow(true, int.MinValue)]
        public void IncomingWiperEventsPreserveCarTargetsWholeTrainAndRepeatedDispatch(bool enabled, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingWiperEventsPreserveCarTargetsWholeTrainAndRepeatedDispatch), new object[] { enabled, carIndex }))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;
                TrainEventMessage message = new TrainEventMessage
                {
                    User = user,
                    TrainEvent = enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff,
                    CarIndex = carIndex,
                };

                message.HandleMessage();
                message.HandleMessage();

                for (int index = 0; index < fixture.Train.Cars.Count; index++)
                {
                    bool targeted = carIndex < 0 || carIndex == index;
                    AssertWiperSounds(fixture.SoundEvents[index], enabled, targeted ? 2 : 0);
                    if (index < fixture.Locomotives.Length)
                        Assert.AreEqual(targeted ? enabled : !enabled, fixture.Locomotives[index].Wiper, $"Car {index}");
                }
                AssertWiperConfirmations(fixture, enabled, carIndex < 0 || carIndex == 0 ? 2 : 0);
            }));
        }

        [TestMethod]
        [DataRow(TrainEvent.HeadlightOn, HeadLightState.HeadlightOn, 0)]
        [DataRow(TrainEvent.HeadlightOff, HeadLightState.HeadlightOff, 1)]
        [DataRow(TrainEvent.HeadlightDim, HeadLightState.HeadlightDimmed, 2)]
        [DataRow(TrainEvent.HeadlightOn, HeadLightState.HeadlightOn, -1)]
        [DataRow(TrainEvent.HeadlightOff, HeadLightState.HeadlightOff, int.MinValue)]
        public void IncomingNonWiperEventsKeepNativeDispatch(TrainEvent trainEvent, HeadLightState expectedHeadlight, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingNonWiperEventsKeepNativeDispatch), new object[] { trainEvent, expectedHeadlight, carIndex }))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                {
                    locomotive.Headlight = HeadLightState.HeadlightDimmed;
                    locomotive.Wiper = true;
                }

                new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = carIndex }.HandleMessage();

                for (int index = 0; index < fixture.Train.Cars.Count; index++)
                {
                    bool targeted = carIndex < 0 || carIndex == index;
                    Assert.AreSequenceEqual(targeted ? new[] { trainEvent } : Array.Empty<TrainEvent>(), fixture.SoundEvents[index]);
                    if (index < fixture.Locomotives.Length)
                    {
                        Assert.AreEqual(targeted ? expectedHeadlight : HeadLightState.HeadlightDimmed, fixture.Locomotives[index].Headlight);
                        Assert.IsTrue(fixture.Locomotives[index].Wiper);
                    }
                }
                Assert.IsEmpty(fixture.Confirmations);
            }));
        }

        [TestMethod]
        [DataRow(TrainEvent.WiperOn, 3)]
        [DataRow(TrainEvent.WiperOff, int.MaxValue)]
        [DataRow(TrainEvent.HeadlightOn, 3)]
        public void IncomingInvalidCarIndexKeepsTraceErrorWithoutDispatch(TrainEvent trainEvent, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingInvalidCarIndexKeepsTraceErrorWithoutDispatch), new object[] { trainEvent, carIndex }))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                using (StringWriter output = new StringWriter())
                {
                    using (TextWriterTraceListener listener = new TextWriterTraceListener(output))
                    {
                        Trace.Listeners.Add(listener);
                        try
                        {
                            new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = carIndex }.HandleMessage();
                            listener.Flush();

                            Assert.Contains($"Invalid TrainCar Index {carIndex}", output.ToString());
                            AssertNoDispatch(fixture);
                            foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                            {
                                Assert.IsFalse(locomotive.Wiper);
                                Assert.AreEqual(HeadLightState.HeadlightOff, locomotive.Headlight);
                            }
                        }
                        finally
                        {
                            Trace.Listeners.Remove(listener);
                        }
                    }
                }
            }));
        }

        [TestMethod]
        [DataRow(TrainEvent.WiperOn)]
        [DataRow(TrainEvent.WiperOff)]
        [DataRow(TrainEvent.HeadlightOn)]
        public void IncomingUnknownPlayerDoesNotDispatch(TrainEvent trainEvent)
        {
            if (InvokeNativeCaseInIsolation(nameof(IncomingUnknownPlayerDoesNotDispatch), new object[] { trainEvent }))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(null, user =>
            {
                new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = -1 }.HandleMessage();

                AssertNoDispatch(fixture);
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.IsFalse(locomotive.Wiper);
            }));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void WiperPayloadRoundTripIsInertAndKeepsTheFirstBooleanLayout(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(WiperPayloadRoundTripIsInertAndKeepsTheFirstBooleanLayout), new object[] { enabled }))
                return;

            WithNativeFixture(fixture =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;

                WiperState state = new WiperState(enabled);
                byte[] payload = MemoryPackSerializer.Serialize(state);
                WiperState restored = MemoryPackSerializer.Deserialize<WiperState>(payload);

                Assert.IsNotNull(restored);
                Assert.AreEqual(enabled, restored.Enabled);
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(new WiperStateBooleanOnlyFixture(enabled)), payload);
                AssertNoDispatch(fixture);
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.AreEqual(!enabled, locomotive.Wiper);
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void NewerSerializedWiperFixtureCanBeReadWithoutApplyingItsState(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(NewerSerializedWiperFixtureCanBeReadWithoutApplyingItsState), new object[] { enabled }))
                return;

            WithNativeFixture(fixture =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;
                byte[] payload = MemoryPackSerializer.Serialize(new WiperStateWithAppendedFieldFixture(enabled, 173));

                WiperState restored = MemoryPackSerializer.Deserialize<WiperState>(payload);
                WiperStateBooleanOnlyFixture baseline = MemoryPackSerializer.Deserialize<WiperStateBooleanOnlyFixture>(payload);

                Assert.AreEqual(enabled, restored.Enabled);
                Assert.AreEqual(enabled, baseline.Enabled);
                AssertNoDispatch(fixture);
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.AreEqual(!enabled, locomotive.Wiper);
            });
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void OlderWiperPayloadDefaultsOnlyTheAppendedFixtureMember(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(OlderWiperPayloadDefaultsOnlyTheAppendedFixtureMember), new object[] { enabled }))
                return;

            byte[] payload = MemoryPackSerializer.Serialize(new WiperStateBooleanOnlyFixture(enabled));

            WiperState restored = MemoryPackSerializer.Deserialize<WiperState>(payload);
            WiperStateWithAppendedFieldFixture extended = MemoryPackSerializer.Deserialize<WiperStateWithAppendedFieldFixture>(payload);

            Assert.AreEqual(enabled, restored.Enabled);
            Assert.AreEqual(enabled, extended.Enabled);
            Assert.AreEqual(0, extended.Marker);
        }

        [TestMethod]
        [DataRow(TrainEvent.WiperOn, 0)]
        [DataRow(TrainEvent.WiperOff, -1)]
        [DataRow(TrainEvent.HeadlightOn, int.MaxValue)]
        public void CurrentTrainEventMessageKeepsItsProtocolAndSerializedLayout(TrainEvent trainEvent, int carIndex)
        {
            if (InvokeNativeCaseInIsolation(nameof(CurrentTrainEventMessageKeepsItsProtocolAndSerializedLayout), new object[] { trainEvent, carIndex }))
                return;

            WithNativeFixture(fixture => WithOnlineTrain(fixture.Train, user =>
            {
                TrainEventMessage message = new TrainEventMessage { User = user, TrainEvent = trainEvent, CarIndex = carIndex };
                byte[] payload = MemoryPackSerializer.Serialize(message);
                byte[] originalLayout = MemoryPackSerializer.Serialize(new Protocol24TrainEventMessageFixture(user, trainEvent, carIndex));

                TrainEventMessage restored = MemoryPackSerializer.Deserialize<TrainEventMessage>(payload);

                Assert.AreSequenceEqual(originalLayout, payload);
                Assert.AreEqual(user, restored.User);
                Assert.AreEqual(trainEvent, restored.TrainEvent);
                Assert.AreEqual(carIndex, restored.CarIndex);
                Assert.AreEqual(24, MultiPlayerManager.ProtocolVersion);
                Assert.AreEqual(7, (int)MessageType.TrainEvent);
                AssertNoDispatch(fixture);
            }));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void NativeTrainDispatchesRepeatedWiperEventsToEveryCar(bool enabled)
        {
            if (InvokeNativeCaseInIsolation(nameof(NativeTrainDispatchesRepeatedWiperEventsToEveryCar), new object[] { enabled }))
                return;

            WithNativeFixture(fixture =>
            {
                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    locomotive.Wiper = !enabled;

                TrainEvent wiperEvent = enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff;
                fixture.Train.SignalEvent(wiperEvent);
                fixture.Train.SignalEvent(wiperEvent);

                foreach (MSTSLocomotive locomotive in fixture.Locomotives)
                    Assert.AreEqual(enabled, locomotive.Wiper);
                foreach (List<TrainEvent> events in fixture.SoundEvents)
                    AssertWiperSounds(events, enabled, 2);
                AssertWiperConfirmations(fixture, enabled, 2);
            });
        }

        [TestMethod]
        public async Task IsolatedNativeWiperChecksAllowSubsequentTestHostExploreStartupAsync()
        {
            Assert.IsFalse(NativeTestIsolation.IsWorkerProcess);
            ToggleWipersPreservesNativeStateSoundAndRepeatedPlayerConfirmation(true);
            CabSwitchesRoundTripWithoutApplyingUntilReplayDispatch(false);
            IncomingWiperEventsPreserveCarTargetsWholeTrainAndRepeatedDispatch(true, -1);

            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext);
            Simulation simulator = await fixture.CreateSimulator(false, TestContext.CancellationToken).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, TestContext.CancellationToken).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(TestContext.CancellationToken);

            Assert.IsNotNull(simulator.OriginalPlayerTrain);
            Assert.HasCount(1, simulator.OriginalPlayerTrain.Cars);
            TrainSaveState snapshot = await simulator.OriginalPlayerTrain.Snapshot().ConfigureAwait(false);
            Assert.HasCount(1, snapshot.TrainCars);
            Assert.HasCount(1, snapshot.RoutePathSaveState.RoutePaths);
            Assert.AreSequenceEqual(expected, snapshot.RoutePathSaveState.RoutePaths[0].RouteElements.Select(element => element.TrackCircuitSectionIndex).ToArray());
        }

        private bool InvokeNativeCaseInIsolation(string methodName, object[] arguments)
        {
            return NativeTestIsolation.InvokeAsync(typeof(CabControlCommandingTests), methodName, arguments, TestContext).GetAwaiter().GetResult();
        }

        private static void AssertWiperSounds(List<TrainEvent> events, bool enabled, int count)
        {
            Assert.HasCount(count, events);
            foreach (TrainEvent trainEvent in events)
                Assert.AreEqual(enabled ? TrainEvent.WiperOn : TrainEvent.WiperOff, trainEvent);
        }

        private static void AssertWiperConfirmations(NativeWiperFixture fixture, bool enabled, int count)
        {
            Assert.HasCount(count, fixture.Confirmations);
            foreach (DisplayMessageEventArgs confirmation in fixture.Confirmations)
            {
                Assert.AreEqual($"{CabControl.Wipers}/{ConfirmLevel.None}", confirmation.Key);
                Assert.AreEqual($"{Simulation.Catalog.GetString("Wipers")}: {Simulation.Catalog.GetString(enabled ? "on" : "off")}", confirmation.Text);
                Assert.AreEqual(1.5d, confirmation.Duration);
            }
        }

        private static void AssertNoDispatch(NativeWiperFixture fixture)
        {
            foreach (List<TrainEvent> events in fixture.SoundEvents)
                Assert.IsEmpty(events);
            Assert.IsEmpty(fixture.Confirmations);
        }

        private static void AssertCabSwitchConfirmations(NativeWiperFixture fixture, bool enabled)
        {
            Assert.HasCount(2, fixture.Confirmations);
            string setting = Simulation.Catalog.GetString(enabled ? "on" : "off");
            Assert.AreEqual($"{CabControl.Wipers}/{ConfirmLevel.None}", fixture.Confirmations[0].Key);
            Assert.AreEqual($"{Simulation.Catalog.GetString("Wipers")}: {setting}", fixture.Confirmations[0].Text);
            Assert.AreEqual($"{CabControl.CabLight}/{ConfirmLevel.None}", fixture.Confirmations[1].Key);
            Assert.AreEqual($"{Simulation.Catalog.GetString("Cab Light")}: {setting}", fixture.Confirmations[1].Text);
        }

        private static void WithNativeFixture(Action<NativeWiperFixture> test)
        {
            WithNativeFixtureAsync(fixture =>
            {
                test(fixture);
                return Task.CompletedTask;
            }).GetAwaiter().GetResult();
        }

        private static async Task WithNativeFixtureAsync(Func<NativeWiperFixture, Task> test)
        {
            Assert.IsTrue(NativeTestIsolation.IsWorkerProcess, "Native cab control fixtures must run in a worker process.");

            Simulation previousInstance = Simulation.Instance;
            ICatalog previousCatalog = Simulation.Catalog;
            PropertyInfo instanceProperty = typeof(Simulation).GetProperty(nameof(Simulation.Instance));
            PropertyInfo catalogProperty = typeof(Simulation).GetProperty(nameof(Simulation.Catalog));
            try
            {
                catalogProperty.SetValue(null, CatalogManager.Catalog);
                Simulation simulator = (Simulation)RuntimeHelpers.GetUninitializedObject(typeof(Simulation));
                ProfileUserSettingsModel settings = new ProfileUserSettingsModel { Confirmations = true, NotificationsTimeout = 1500 };
                SetField(simulator, typeof(Simulation), "<UserSettings>k__BackingField", settings);
                instanceProperty.SetValue(null, simulator);
                await test(new NativeWiperFixture(simulator)).ConfigureAwait(false);
            }
            finally
            {
                instanceProperty.SetValue(null, previousInstance);
                catalogProperty.SetValue(null, previousCatalog);
            }
        }

        private static void WithOnlineTrain(Train train, Action<string> test)
        {
            const string user = nameof(CabControlCommandingTests);
            Dictionary<string, OnlinePlayer> players = MultiPlayerManager.OnlineTrains.Players;
            bool hadPrevious = players.TryGetValue(user, out OnlinePlayer previousPlayer);
            try
            {
                if (train == null)
                    players.Remove(user);
                else
                {
                    OnlinePlayer player = (OnlinePlayer)RuntimeHelpers.GetUninitializedObject(typeof(OnlinePlayer));
                    player.Train = train;
                    players[user] = player;
                }
                test(user);
            }
            finally
            {
                if (hadPrevious)
                    players[user] = previousPlayer;
                else
                    players.Remove(user);
            }
        }

        private static void SetField(object target, Type declaringType, string name, object value)
        {
            FieldInfo field = declaringType.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.IsNotNull(field, $"Missing fixture field {declaringType.Name}.{name}");
            field.SetValue(target, value);
        }

        private sealed class TestMasterKey : MasterKey
        {
            public TestMasterKey(MSTSLocomotive locomotive) : base(locomotive)
            {
                Mode = ModeType.Manual;
                Timer.Setup(5);
            }
        }

        private sealed class NativeWiperFixture
        {
            public Simulation Simulator { get; }
            public Train Train { get; }
            public MSTSLocomotive[] Locomotives { get; }
            public MSTSWagon Wagon { get; }
            public List<TrainEvent>[] SoundEvents { get; }
            public List<DisplayMessageEventArgs> Confirmations { get; } = new List<DisplayMessageEventArgs>();

            public NativeWiperFixture(Simulation simulator)
            {
                Simulator = simulator;
                Confirmer confirmer = new Confirmer(simulator);
                confirmer.DisplayMessage += (_, args) => Confirmations.Add(args);
                SetField(simulator, typeof(Simulation), "<Confirmer>k__BackingField", confirmer);

                Locomotives = new[]
                {
                    (MSTSLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSDieselLocomotive)),
                    (MSTSLocomotive)RuntimeHelpers.GetUninitializedObject(typeof(MSTSDieselLocomotive)),
                };
                Wagon = (MSTSWagon)RuntimeHelpers.GetUninitializedObject(typeof(MSTSWagon));
                Train = (Train)RuntimeHelpers.GetUninitializedObject(typeof(Train));
                List<TrainCar> cars = new List<TrainCar> { Locomotives[0], Locomotives[1], Wagon };
                SetField(Train, typeof(Train), "<Cars>k__BackingField", cars);
                Simulator.PlayerLocomotive = Locomotives[0];
                SoundEvents = new List<TrainEvent>[cars.Count];
                for (int index = 0; index < cars.Count; index++)
                {
                    SetField(cars[index], typeof(TrainCar), "<Train>k__BackingField", Train);
                    List<TrainEvent> events = new List<TrainEvent>();
                    SoundEvents[index] = events;
                    MSTSWagon wagon = (MSTSWagon)cars[index];
                    wagon.OnCarSound += (sender, args) =>
                    {
                        Assert.AreSame(wagon, sender);
                        Assert.IsNull(args.Owner);
                        events.Add(args.SoundEvent);
                    };
                }
            }
        }
    }
}
