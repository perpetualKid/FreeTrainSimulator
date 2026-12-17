using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Scripting.Api.PowerSupply;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.World;

using Tests.FreeTrainSimulator.Simulator;

using Hazard = Orts.Simulation.World.Hazard;
using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ManualThrottleRoundTripsFromOriginAsync(bool notched)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ManualThrottleRoundTripsFromOriginAsync), [notched], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-manual-throttle-");
            try
            {
                Simulation simulator = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "content")).ConfigureAwait(false);
                MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                typeof(Simulation).GetProperty(nameof(Simulation.OriginalPlayerTrain)).SetValue(simulator, null);
                if (notched)
                    typeof(MSTSLocomotive).GetProperty(nameof(MSTSLocomotive.ThrottleController)).SetValue(locomotive, new MSTSNotchController(2));
                MSTSLocomotiveViewer cabViewer = CreateRefillViewer(simulator, out Viewer viewer);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    double origin = simulator.ClockTime;
                    string path = Path.Combine(directory.FullName, "target" + FileNameExtensions.ReplayFile);
                    await log.CaptureReplaySave(Path.Combine(directory.FullName, "earlier" + FileNameExtensions.ReplayFile), origin).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    simulator.Update(0.25);
                    double pressClock = simulator.ClockTime;
                    TriggerKey(viewer, UserCommand.ControlThrottleIncrease, KeyEventType.KeyPressed);
                    if (!notched)
                        Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    simulator.Update(0.25);
                    double releaseClock = simulator.ClockTime;
                    TriggerKey(viewer, UserCommand.ControlThrottleIncrease, KeyEventType.KeyReleased);
                    float heldValue = locomotive.ThrottleController.CurrentValue;
                    Assert.IsGreaterThan(0, heldValue);
                    if (!notched)
                    {
                        CabViewDiscreteRenderer throttle = CreateCabPointerControl(viewer, CabViewControlType.Throttle, CabViewControlStyle.Not_Sprung, out _);
                        throttle.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(2, 0));
                        Assert.AreEqual(heldValue + 0.02f, locomotive.ThrottleController.CurrentValue, 0.00001f);
                    }
                    float setValue = locomotive.ThrottleController.CurrentValue;
                    simulator.Update(0.25);
                    double zeroClock = simulator.ClockTime;
                    if (!notched)
                    {
                        TriggerKey(viewer, UserCommand.ControlThrottleZero, KeyEventType.KeyPressed);
                        Assert.IsLessThan(0, locomotive.ThrottleController.UpdateValue);
                        for (int step = 0; step < 40 && locomotive.ThrottleController.UpdateValue != 0; step++)
                            simulator.Update(0.25);
                        Assert.AreEqual(0, locomotive.ThrottleController.CurrentValue, 0.00001f);
                    }
                    double endpoint = simulator.ClockTime;
                    await log.CaptureReplaySave(path, endpoint).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));

                    ReplayEntry<ThrottleReplayRequest>[] entries = log.ReplayHistory.OfType<ReplayEntry<ThrottleReplayRequest>>().ToArray();
                    ThrottleReplayAction[] expected = notched
                        ? [ThrottleReplayAction.IncreasePressed, ThrottleReplayAction.IncreaseReleased]
                        : [ThrottleReplayAction.IncreasePressed, ThrottleReplayAction.IncreaseReleased, ThrottleReplayAction.SetValue, ThrottleReplayAction.ToZero];
                    Assert.AreSequenceEqual(expected, entries.Select(entry => entry.Payload.Action).ToArray());
                    double[] expectedClocks = notched ? [pressClock, releaseClock] : [pressClock, releaseClock, releaseClock, zeroClock];
                    Assert.AreSequenceEqual(expectedClocks, entries.Select(entry => entry.ClockTime).ToArray());

                    locomotive.SetThrottlePercent(0);
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    simulator.Update(0.25);
                    simulator.Update(0.25);
                    Assert.AreEqual(setValue, locomotive.ThrottleController.CurrentValue, 0.00001f);
                    Assert.AreEqual(0, locomotive.ThrottleController.UpdateValue);
                    while (simulator.ClockTime < endpoint)
                        simulator.Update(Math.Min(0.25, endpoint - simulator.ClockTime));
                    Assert.AreEqual(notched ? setValue : 0, locomotive.ThrottleController.CurrentValue, 0.00001f);
                    Assert.IsTrue(log.ReplayComplete);

                    if (!notched)
                    {
                        await log.LoadReplayHistoryAsync(path, endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                        simulator.ClockTime = origin;
                        log.PrepareManualReplay(0);
                        log.BeginReplay(false, 0);
                        simulator.Update(0.25);
                        Assert.IsGreaterThan(0, locomotive.ThrottleController.UpdateValue);
                        viewer.TakeOverReplayForLiveInput();
                        Assert.AreEqual(0, locomotive.ThrottleController.UpdateValue);
                        Assert.IsFalse(log.ReplayOwnsInput);

                        simulator.PendingReplayEntries.Add(new ReplayEntry<ThrottleReplayRequest>(simulator.ClockTime, new ThrottleReplayRequest { Action = ThrottleReplayAction.IncreasePressed }));
                        simulator.PendingReplayEntries.Add(new ReplaySaveMarker(simulator.ClockTime, "unfinished"));
                        log.BeginReplay(false, 0);
                        Assert.ThrowsExactly<InvalidDataException>(() => simulator.Update(0));
                        Assert.IsFalse(log.ReplayComplete);
                        Assert.AreEqual(0, locomotive.ThrottleController.UpdateValue);
                    }
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task HornReplaysFromOriginAndReleasesOnTakeoverAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(HornReplaysFromOriginAndReleasesOnTakeoverAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-horn-replay-");
            try
            {
                Simulation simulator = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "content")).ConfigureAwait(false);
                MSTSLocomotiveViewer cabViewer = CreateRefillViewer(simulator, out Viewer viewer);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                    CabViewDiscreteRenderer horn = CreateCabPointerControl(viewer, CabViewControlType.Horn, CabViewControlStyle.While_Pressed, out _);
                    Hazard hazard = new(locomotive.WorldPosition.WorldLocation);
                    Dictionary<int, Hazard> hazards = (Dictionary<int, Hazard>)typeof(HazardManager)
                        .GetField("hazards", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(simulator.HazardManager);
                    hazards.Add(-1, hazard);
                    typeof(MSTSLocomotive).GetProperty(nameof(MSTSLocomotive.DoesHornTriggerBell)).SetValue(locomotive, true);
                    double origin = simulator.ClockTime;
                    string path = Path.Combine(directory.FullName, "target" + FileNameExtensions.ReplayFile);
                    simulator.Update(0.25);
                    double pressClock = simulator.ClockTime;
                    TriggerKey(viewer, UserCommand.ControlHorn, KeyEventType.KeyPressed);
                    Assert.AreEqual(Hazard.HazardState.LookLeft, hazard.State);
                    horn.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    horn.HandleUserInput(GenericButtonEventType.Down, Point.Zero, Vector2.One);
                    TriggerKey(viewer, UserCommand.ControlHorn, KeyEventType.KeyReleased);
                    Assert.IsTrue(locomotive.ManualHorn);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    simulator.Update(0.25);
                    Assert.AreEqual(SoundState.ContinuousSound, locomotive.BellState);
                    horn.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(locomotive.ManualHorn);
                    simulator.Update(0.25);
                    await log.CaptureReplaySave(Path.Combine(directory.FullName, "earlier" + FileNameExtensions.ReplayFile), simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    simulator.Update(0.25);
                    double endpoint = simulator.ClockTime;
                    await log.CaptureReplaySave(path, endpoint).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, endpoint, TestContext.CancellationToken).ConfigureAwait(false);

                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));
                    CabButtonRequest[] requests = log.ReplayHistory.OfType<ReplayEntry<CabButtonRequest>>().Select(entry => entry.Payload).ToArray();
                    Assert.AreSequenceEqual(new bool?[] { true, false }, requests.Select(request => request.Pressed).ToArray());
                    Assert.IsTrue(requests.All(request => request.Button == CabButton.Horn));
                    Assert.DoesNotContain(entry => entry is ReplayEntry<ManualBellRequest>, log.ReplayHistory);

                    locomotive.BellState = SoundState.Stopped;
                    hazard.State = Hazard.HazardState.Idle1;
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    simulator.Update(pressClock - origin);
                    Assert.IsTrue(locomotive.ManualHorn);
                    Assert.AreEqual(Hazard.HazardState.LookLeft, hazard.State);
                    simulator.Update(0.125);
                    Assert.AreEqual(SoundState.ContinuousSound, locomotive.BellState);
                    TriggerKey(viewer, UserCommand.ControlHorn, KeyEventType.KeyReleased);
                    Assert.IsTrue(log.ReplayOwnsInput);
                    Assert.IsTrue(locomotive.ManualHorn);
                    horn.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(log.ReplayOwnsInput);
                    Assert.IsTrue(locomotive.ManualHorn);
                    locomotive.TCSHorn = true;
                    horn.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(locomotive.ManualHorn);
                    Assert.IsTrue(locomotive.TCSHorn);
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task BrakeButtonsRoundTripFromOriginAndReleaseOnTakeoverAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(BrakeButtonsRoundTripFromOriginAndReleaseOnTakeoverAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-brake-buttons-");
            try
            {
                Simulation simulator = await CreateExploreAsync(true, false, false, Path.Combine(directory.FullName, "content")).ConfigureAwait(false);
                MSTSLocomotiveViewer cabViewer = CreateRefillViewer(simulator, out Viewer viewer);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                    double origin = simulator.ClockTime;
                    string path = Path.Combine(directory.FullName, "target" + FileNameExtensions.ReplayFile);
                    await log.CaptureReplaySave(Path.Combine(directory.FullName, "earlier" + FileNameExtensions.ReplayFile), origin).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    simulator.Update(0.25);
                    double pressClock = simulator.ClockTime;
                    TriggerKey(viewer, UserCommand.ControlBailOff, KeyEventType.KeyPressed);
                    SendRailDriverBailOff(false);
                    Assert.IsTrue(locomotive.BailOff);
                    SendRailDriverBailOff(true);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    simulator.Update(0.25);
                    TriggerKey(viewer, UserCommand.ControlBailOff, KeyEventType.KeyReleased);
                    Assert.IsTrue(locomotive.BailOff);
                    SendRailDriverBailOff(false);
                    Assert.IsFalse(locomotive.BailOff);
                    SendRailDriverBailOff(true);
                    Assert.IsTrue(locomotive.BailOff);
                    SendRailDriverBailOff(false);
                    Assert.IsFalse(locomotive.BailOff);

                    CabViewDiscreteRenderer quick = CreateCabPointerControl(viewer, CabViewControlType.Orts_QuickRelease, CabViewControlStyle.While_Pressed, out _);
                    CabViewDiscreteRenderer overcharge = CreateCabPointerControl(viewer, CabViewControlType.Orts_Overcharge, CabViewControlStyle.While_Pressed, out _);
                    quick.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    overcharge.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    quick.HandleUserInput(GenericButtonEventType.Down, Point.Zero, Vector2.One);
                    Assert.IsTrue(locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    Assert.IsTrue(locomotive.TrainBrakeController.OverchargeButtonPressed);
                    double cabClock = simulator.ClockTime;
                    simulator.Update(0.25);
                    quick.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    overcharge.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    simulator.Update(0.25);
                    double endpoint = simulator.ClockTime;
                    await log.CaptureReplaySave(path, endpoint).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));
                    Assert.HasCount(8, log.ReplayHistory.OfType<ReplayEntry<CabButtonRequest>>());

                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    simulator.Update(pressClock - origin);
                    TriggerKey(viewer, UserCommand.ControlBailOff, KeyEventType.KeyReleased);
                    Assert.IsTrue(locomotive.BailOff);
                    simulator.Update(cabClock - pressClock);
                    Assert.IsFalse(locomotive.BailOff);
                    Assert.IsTrue(locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    Assert.IsTrue(locomotive.TrainBrakeController.OverchargeButtonPressed);
                    quick.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(log.ReplayOwnsInput);
                    Assert.IsTrue(locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    Assert.IsFalse(locomotive.TrainBrakeController.OverchargeButtonPressed);
                    quick.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));

                    void SendRailDriverBailOff(bool pressed)
                    {
                        UserCommandArgs<bool> args = new UserCommandArgs<bool>();
                        typeof(UserCommandArgs<bool>).GetProperty(nameof(args.Value)).SetValue(args, pressed);
                        TriggerAnalog(viewer, AnalogUserCommand.BailOff, args);
                    }
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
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
        public async Task PlayerPowerControlsRoundTripFromOriginAsync(bool electric)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(PlayerPowerControlsRoundTripFromOriginAsync), [electric], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-power-replay-");
            try
            {
                Simulation simulator = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "content"),
                    electric ? TractionSwitchDevice.CircuitBreaker : TractionSwitchDevice.None, fitPlayerPowerControls: true).ConfigureAwait(false);
                CreateRefillViewer(simulator, out Viewer viewer);
                MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                MSTSLocomotiveViewer cabViewer = CreatePowerKeyboardViewer(locomotive, electric);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    double origin = simulator.ClockTime;
                    string path = Path.Combine(directory.FullName, "target" + FileNameExtensions.ReplayFile);
                    await log.CaptureReplaySave(Path.Combine(directory.FullName, "earlier" + FileNameExtensions.ReplayFile), origin).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);

                    LocomotivePowerSupply script = Assert.IsInstanceOfType<Orts.Scripting.Api.PowerSupply.LocomotivePowerSupply>(typeof(ScriptedLocomotivePowerSupply)
                        .GetField("abstractScript", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(locomotive.LocomotivePowerSupply));
                    List<PowerSupplyEvent> events = new List<PowerSupplyEvent>();
                    Action<PowerSupplyEvent> forward = script.SignalEventToBatterySwitch;
                    script.SignalEventToBatterySwitch = evt => { events.Add(evt); forward(evt); };
                    script.CurrentHelperEnginesState = () => DieselEngineState.Running;
                    script.SignalEventToHelperEngines = events.Add;
                    if (script is DefaultDieselPowerSupply diesel)
                    {
                        diesel.CurrentDieselEngineState = _ => DieselEngineState.Stopped;
                        diesel.SignalEventToDieselEngine = (evt, index) =>
                        {
                            Assert.AreEqual(0, index);
                            events.Add(evt);
                        };
                    }

                    simulator.Update(0.25);
                    double pressClock = simulator.ClockTime;
                    BatterySwitch battery = locomotive.LocomotivePowerSupply.BatterySwitch;
                    Assert.AreEqual(BatterySwitch.ModeType.PushButtons, battery.Mode);
                    PowerSupplyEvent order = battery.CommandSwitch ? PowerSupplyEvent.OpenBatterySwitch : PowerSupplyEvent.CloseBatterySwitch;
                    events.Clear();
                    TriggerKey(viewer, UserCommand.ControlBatterySwitchClose, KeyEventType.KeyPressed);
                    Assert.IsTrue(battery.CommandButtonOn);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    simulator.Update(0.25);
                    TriggerKey(viewer, UserCommand.ControlBatterySwitchClose, KeyEventType.KeyReleased);
                    TriggerKey(viewer, UserCommand.ControlServiceRetention, KeyEventType.KeyPressed);
                    TriggerKey(viewer, UserCommand.ControlServiceRetentionCancellation, KeyEventType.KeyPressed);
                    TriggerKey(viewer, UserCommand.ControlServiceRetentionCancellation, KeyEventType.KeyReleased);
                    TriggerKey(viewer, UserCommand.ControlServiceRetention, KeyEventType.KeyReleased);

                    CabViewDiscreteRenderer cancel = CreateCabPointerControl(viewer, CabViewControlType.Orts_Service_Retention_Cancellation_Button,
                        CabViewControlStyle.While_Pressed, out _);
                    cancel.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    cancel.HandleUserInput(GenericButtonEventType.Down, Point.Zero, Vector2.One);
                    Assert.AreEqual(PowerSupplyEvent.ServiceRetentionCancellationButtonPressed, events[^1]);
                    cancel.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    CabViewDiscreteRenderer batteryOpen = CreateCabPointerControl(viewer, CabViewControlType.Orts_Battery_Switch_Command_Button_Open,
                        CabViewControlStyle.None, out _);
                    batteryOpen.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    batteryOpen.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(50, 0));
                    Assert.IsFalse(battery.CommandButtonOff);
                    batteryOpen.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(1, 0));
                    Assert.IsTrue(battery.CommandButtonOff);
                    batteryOpen.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(battery.CommandButtonOff);
                    if (!electric)
                        TriggerKey(viewer, UserCommand.ControlDieselPlayer, KeyEventType.KeyPressed);
                    ElectricTrainSupplySwitch supplySwitch = locomotive.LocomotivePowerSupply.ElectricTrainSupplySwitch;
                    Assert.AreEqual(ElectricTrainSupplySwitch.ModeType.Switch, supplySwitch.Mode);
                    bool etsInitiallyOn = supplySwitch.CommandSwitch;
                    TriggerKey(viewer, UserCommand.ControlElectricTrainSupply, KeyEventType.KeyPressed);
                    Assert.AreEqual(!etsInitiallyOn, supplySwitch.CommandSwitch);
                    CabViewDiscreteRenderer supplyControl = CreateCabPointerControl(viewer, CabViewControlType.Orts_Electric_Train_Supply_Command_Switch,
                        CabViewControlStyle.OnOff, out _);
                    supplyControl.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    Assert.AreEqual(etsInitiallyOn, supplySwitch.CommandSwitch);
                    TriggerKey(viewer, UserCommand.ControlDieselHelper, KeyEventType.KeyPressed);

                    List<PowerSupplyEvent> expected = [PowerSupplyEvent.CloseBatterySwitchButtonPressed, order, PowerSupplyEvent.CloseBatterySwitchButtonReleased,
                        PowerSupplyEvent.ServiceRetentionButtonPressed];
                    if (!electric)
                        expected.AddRange([PowerSupplyEvent.ServiceRetentionCancellationButtonPressed, PowerSupplyEvent.ServiceRetentionCancellationButtonReleased]);
                    expected.AddRange([PowerSupplyEvent.ServiceRetentionButtonReleased, PowerSupplyEvent.ServiceRetentionCancellationButtonPressed,
                        PowerSupplyEvent.ServiceRetentionCancellationButtonReleased, PowerSupplyEvent.OpenBatterySwitchButtonPressed, PowerSupplyEvent.OpenBatterySwitchButtonReleased]);
                    if (!electric)
                        expected.Add(PowerSupplyEvent.StartEngine);
                    expected.Add(etsInitiallyOn ? PowerSupplyEvent.SwitchOffElectricTrainSupply : PowerSupplyEvent.SwitchOnElectricTrainSupply);
                    expected.Add(etsInitiallyOn ? PowerSupplyEvent.SwitchOnElectricTrainSupply : PowerSupplyEvent.SwitchOffElectricTrainSupply);
                    expected.Add(PowerSupplyEvent.StopEngine);
                    Assert.AreSequenceEqual(expected, events);

                    simulator.Update(0.25);
                    double endpoint = simulator.ClockTime;
                    await log.CaptureReplaySave(path, endpoint).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    events.Clear();
                    simulator.Update(endpoint - origin);
                    Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                    Assert.AreSequenceEqual(expected, events);

                    simulator.ClockTime = origin;
                    await log.LoadReplayHistoryAsync(path, endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    events.Clear();
                    simulator.Update(pressClock - origin);
                    TriggerKey(viewer, UserCommand.ControlBatterySwitchClose, KeyEventType.KeyReleased);
                    Assert.IsTrue(log.ReplayActive);
                    log.TakeOverReplay();
                    Assert.AreSequenceEqual(new[] { PowerSupplyEvent.CloseBatterySwitchButtonPressed, order, PowerSupplyEvent.CloseBatterySwitchButtonReleased }, events);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));

                    events.Clear();
                    TriggerKey(viewer, UserCommand.ControlBatterySwitchClose, KeyEventType.KeyPressed);
                    CommandSwitchSaveState heldBattery = await battery.Snapshot().ConfigureAwait(false);
                    log.ReleaseLivePowerButtons(locomotive.LocomotivePowerSupply);
                    log.ReleaseLivePowerButtons(locomotive.LocomotivePowerSupply);
                    Assert.IsFalse(battery.CommandButtonOn);
                    Assert.AreSequenceEqual(new[] { PowerSupplyEvent.CloseBatterySwitchButtonPressed, order, PowerSupplyEvent.CloseBatterySwitchButtonReleased }, events);

                    await battery.Restore(heldBattery).ConfigureAwait(false);
                    Assert.IsTrue(battery.CommandButtonOn);
                    events.Clear();
                    log.ReleaseRestoredPlayerBatteryButtons();
                    Assert.IsFalse(battery.CommandButtonOn);
                    Assert.AreSequenceEqual(new[] { PowerSupplyEvent.CloseBatterySwitchButtonReleased }, events);
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        private static MSTSLocomotiveViewer CreatePowerKeyboardViewer(MSTSLocomotive locomotive, bool electric)
        {
            MSTSLocomotiveViewer viewer = (MSTSLocomotiveViewer)RuntimeHelpers.GetUninitializedObject(
                electric ? typeof(MSTSElectricLocomotiveViewer) : typeof(MSTSDieselLocomotiveViewer));
            viewer.GetType().GetField(electric ? "electricLocomotive" : "dieselLocomotive", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, locomotive);
            typeof(MSTSLocomotiveViewer).GetField("locomotive", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, locomotive);
            typeof(TrainCarViewer).GetField("<Car>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, locomotive);
            return viewer;
        }

        [TestMethod]
        [DataRow(TractionSwitchDevice.CircuitBreaker)]
        [DataRow(TractionSwitchDevice.TractionCutOffRelay)]
        public async Task TractionSwitchReplaysFromOriginAndSettledCheckpointAsync(TractionSwitchDevice device)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(TractionSwitchReplaysFromOriginAndSettledCheckpointAsync), [device], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-traction-replay-");
            try
            {
                bool electric = device == TractionSwitchDevice.CircuitBreaker;
                Simulation simulator = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "content"), device).ConfigureAwait(false);
                CreateRefillViewer(simulator, out Viewer viewer);
                MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                MSTSLocomotiveViewer cabViewer = CreatePowerKeyboardViewer(locomotive, electric);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    double origin = simulator.ClockTime;
                    string PathFor(string stem) => Path.Combine(directory.FullName, stem + FileNameExtensions.ReplayFile);
                    ScriptedCircuitBreaker breaker = (locomotive.LocomotivePowerSupply as ScriptedElectricPowerSupply)?.CircuitBreaker;
                    ScriptedTractionCutOffRelay relay = (locomotive.LocomotivePowerSupply as ScriptedDieselPowerSupply)?.TractionCutOffRelay;
                    List<PowerSupplyEvent> events = new List<PowerSupplyEvent>();
                    object script = typeof(ScriptedLocomotivePowerSupply).GetField("abstractScript", BindingFlags.Instance | BindingFlags.NonPublic)
                        .GetValue(locomotive.LocomotivePowerSupply);
                    if (electric)
                    {
                        DefaultElectricPowerSupply supply = Assert.IsInstanceOfType<DefaultElectricPowerSupply>(script);
                        supply.SignalEventToCircuitBreaker = evt => { events.Add(evt); breaker.HandleEvent(evt); };
                    }
                    else
                    {
                        DefaultDieselPowerSupply supply = Assert.IsInstanceOfType<DefaultDieselPowerSupply>(script);
                        supply.SignalEventToTractionCutOffRelay = evt => { events.Add(evt); relay.HandleEvent(evt); };
                    }
                    CircuitBreakerSaveState initial = await SnapshotSwitchAsync().ConfigureAwait(false);
                    await log.CaptureReplaySave(PathFor("settled"), origin).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);

                    simulator.Update(0.125);
                    log.ReplayHistory.Add(new ReplaySaveMarker(simulator.ClockTime, "unchecked"));
                    simulator.Update(0.125);
                    double pressClock = simulator.ClockTime;
                    UserCommand closeKey = electric ? UserCommand.ControlCircuitBreakerClosingOrder : UserCommand.ControlTractionCutOffRelayClosingOrder;
                    PowerSupplyEvent order = electric
                        ? initial.DriverClosingOrder ? PowerSupplyEvent.OpenCircuitBreaker : PowerSupplyEvent.CloseCircuitBreaker
                        : initial.DriverClosingOrder ? PowerSupplyEvent.OpenTractionCutOffRelay : PowerSupplyEvent.CloseTractionCutOffRelay;
                    PowerSupplyEvent pressClose = electric ? PowerSupplyEvent.CloseCircuitBreakerButtonPressed : PowerSupplyEvent.CloseTractionCutOffRelayButtonPressed;
                    PowerSupplyEvent releaseClose = electric ? PowerSupplyEvent.CloseCircuitBreakerButtonReleased : PowerSupplyEvent.CloseTractionCutOffRelayButtonReleased;
                    PowerSupplyEvent pressOpen = electric ? PowerSupplyEvent.OpenCircuitBreakerButtonPressed : PowerSupplyEvent.OpenTractionCutOffRelayButtonPressed;
                    PowerSupplyEvent releaseOpen = electric ? PowerSupplyEvent.OpenCircuitBreakerButtonReleased : PowerSupplyEvent.OpenTractionCutOffRelayButtonReleased;
                    events.Clear();
                    TriggerKey(viewer, closeKey, KeyEventType.KeyPressed);
                    Assert.AreNotEqual(initial.DriverClosingOrder, (await SnapshotSwitchAsync().ConfigureAwait(false)).DriverClosingOrder);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(PathFor("held"), simulator.ClockTime));
                    CabViewDiscreteRenderer close = CreateCabPointerControl(viewer, electric
                        ? CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Order : CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Order,
                        CabViewControlStyle.While_Pressed, out _);
                    close.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    close.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    simulator.Update(0.25);
                    TriggerKey(viewer, closeKey, KeyEventType.KeyReleased);
                    CabViewDiscreteRenderer open = CreateCabPointerControl(viewer, electric
                        ? CabViewControlType.Orts_Circuit_Breaker_Driver_Opening_Order : CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Opening_Order,
                        CabViewControlStyle.While_Pressed, out _);
                    open.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    open.HandleUserInput(GenericButtonEventType.Down, Point.Zero, Vector2.One);
                    Assert.AreEqual(pressOpen, events[^1]);
                    open.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    CabViewDiscreteRenderer authorize = CreateCabPointerControl(viewer, electric
                        ? CabViewControlType.Orts_Circuit_Breaker_Driver_Closing_Authorization : CabViewControlType.Orts_Traction_CutOff_Relay_Driver_Closing_Authorization,
                        CabViewControlStyle.OnOff, out _);
                    authorize.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    authorize.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    PowerSupplyEvent authorization = electric
                        ? initial.DriverClosingAuthorization ? PowerSupplyEvent.RemoveCircuitBreakerClosingAuthorization : PowerSupplyEvent.GiveCircuitBreakerClosingAuthorization
                        : initial.DriverClosingAuthorization ? PowerSupplyEvent.RemoveTractionCutOffRelayClosingAuthorization : PowerSupplyEvent.GiveTractionCutOffRelayClosingAuthorization;
                    close.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    close.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    PowerSupplyEvent closeOrder = electric ? PowerSupplyEvent.CloseCircuitBreaker : PowerSupplyEvent.CloseTractionCutOffRelay;
                    PowerSupplyEvent openOrder = electric ? PowerSupplyEvent.OpenCircuitBreaker : PowerSupplyEvent.OpenTractionCutOffRelay;
                    PowerSupplyEvent[] expected = [order, pressClose, releaseClose, pressOpen, releaseOpen, authorization, closeOrder, pressClose, openOrder, releaseClose];
                    Assert.AreSequenceEqual(expected, events);

                    CircuitBreakerSaveState end = await SnapshotSwitchAsync().ConfigureAwait(false);
                    CircuitBreakerSaveState inFlight = await SnapshotSwitchAsync().ConfigureAwait(false);
                    inFlight.CircuitBreakerState = CircuitBreakerState.Closing;
                    inFlight.TractionCutOffRelayState = TractionCutOffRelayState.Closing;
                    await RestoreSwitchAsync(inFlight).ConfigureAwait(false);
                    await log.CaptureReplaySave(PathFor("closing"), simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await RestoreSwitchAsync(end).ConfigureAwait(false);
                    simulator.Update(0.25);
                    double endpoint = simulator.ClockTime;
                    await log.CaptureReplaySave(PathFor("target"), endpoint).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);

                    await log.LoadReplayHistoryAsync(PathFor("target"), endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                    int checkpoint = log.FindReplayCheckpoint(_ => true);
                    Assert.AreEqual("settled", Assert.IsInstanceOfType<ReplaySaveMarker>(log.ReplayHistory[checkpoint]).FileStem);
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(marker => marker.FileStem == "closing"));
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(marker => marker.FileStem == "unchecked"));
                    Assert.AreSequenceEqual(new[] { initial.DriverClosingOrder ? TractionSwitchAction.OpenOrder : TractionSwitchAction.CloseOrder,
                        TractionSwitchAction.PressCloseButton, TractionSwitchAction.ReleaseCloseButton,
                        TractionSwitchAction.PressOpenButton, TractionSwitchAction.ReleaseOpenButton,
                        initial.DriverClosingAuthorization ? TractionSwitchAction.RemoveClosingAuthorization : TractionSwitchAction.GiveClosingAuthorization,
                        TractionSwitchAction.CloseOrder, TractionSwitchAction.PressCloseButton, TractionSwitchAction.OpenOrder, TractionSwitchAction.ReleaseCloseButton },
                        log.ReplayHistory.OfType<ReplayEntry<TractionSwitchRequest>>().Select(entry => entry.Payload.Action).ToArray());

                    foreach (int start in new[] { 0, checkpoint + 1 })
                    {
                        simulator.ClockTime = origin;
                        await RestoreSwitchAsync(initial).ConfigureAwait(false);
                        await log.LoadReplayHistoryAsync(PathFor("target"), endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                        log.PrepareManualReplay(start);
                        log.BeginReplay(false, 0);
                        events.Clear();
                        simulator.Update(endpoint - origin);
                        Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                        Assert.AreSequenceEqual(expected, events);
                        Assert.AreEqual(end.DriverClosingOrder, (await SnapshotSwitchAsync().ConfigureAwait(false)).DriverClosingOrder);
                    }

                    simulator.ClockTime = origin;
                    await RestoreSwitchAsync(initial).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(PathFor("target"), endpoint, TestContext.CancellationToken).ConfigureAwait(false);
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    events.Clear();
                    simulator.Update(pressClock - origin);
                    TriggerKey(viewer, closeKey, KeyEventType.KeyReleased);
                    close.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.IsTrue(log.ReplayActive, "A stray live release must not steal a replay-owned button.");
                    log.TakeOverReplay();
                    Assert.IsFalse(log.ReplayOwnsInput);
                    Assert.AreSequenceEqual(new[] { order, pressClose, releaseClose }, events);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(PathFor("interrupted"), simulator.ClockTime));

                    ValueTask<CircuitBreakerSaveState> SnapshotSwitchAsync() => electric ? breaker.Snapshot() : relay.Snapshot();
                    ValueTask RestoreSwitchAsync(CircuitBreakerSaveState state) => electric ? breaker.Restore(state) : relay.Restore(state);
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task DieselRelayJournalReplaysFromOriginAndSettledSuccessorAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DieselRelayJournalReplaysFromOriginAndSettledSuccessorAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-relay-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, TractionSwitchDevice.TractionCutOffRelay).ConfigureAwait(false);
                CreateRefillViewer(live, out Viewer viewer);
                CreatePowerKeyboardViewer(live.PlayerLocomotive, false).RegisterUserCommandHandling();
                ScriptedTractionCutOffRelay relay = GetRelay(live);
                Assert.AreEqual(TractionCutOffRelayState.Open, relay.State);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.ControlTractionCutOffRelayClosingOrder, KeyEventType.KeyPressed);
                Assert.IsTrue(relay.DriverClosingOrder);
                TriggerKey(viewer, UserCommand.ControlTractionCutOffRelayClosingOrder, KeyEventType.KeyReleased);
                live.Update(0.125);
                Assert.AreEqual(TractionCutOffRelayState.Closing, relay.State);
                InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.Contains("settled traction cut-off relay", error.Message);
                Assert.IsTrue(recording.RecordingActive);
                Guid closing = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(closing));
                
                for (int step = 0; step < 20; step++)
                    live.Update(0.125);

                Assert.AreEqual(TractionCutOffRelayState.Closed, relay.State);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Update(0.125);
                Guid stillClosed = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(stillClosed));
                TriggerKey(viewer, UserCommand.ControlTractionCutOffRelayClosingOrder, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlTractionCutOffRelayClosingOrder, KeyEventType.KeyReleased);
                live.Update(0.125);
                Assert.AreEqual(TractionCutOffRelayState.Open, relay.State);
                Assert.IsTrue(relay.DriverOpeningOrder);
                Guid opened = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(opened));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                ScriptedTractionCutOffRelay closingReplay = await ReplayAsync(closing, 1).ConfigureAwait(false);
                Assert.AreEqual(TractionCutOffRelayState.Closing, closingReplay.State);
                Assert.IsTrue(closingReplay.DriverClosingOrder);
                Assert.AreEqual(TractionCutOffRelayState.Closed, (await ReplayAsync(stillClosed, 2).ConfigureAwait(false)).State);
                for (int segment = 1; segment <= 2; segment++)
                {
                    ScriptedTractionCutOffRelay openedReplay = await ReplayAsync(opened, segment).ConfigureAwait(false);
                    Assert.AreEqual(TractionCutOffRelayState.Open, openedReplay.State);
                    Assert.IsTrue(openedReplay.DriverOpeningOrder);
                    Assert.IsFalse(openedReplay.DriverClosingOrder);
                }

                async Task<ScriptedTractionCutOffRelay> ReplayAsync(Guid marker, int segment)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    if (marker == stillClosed)
                    {
                        FieldInfo scriptField = typeof(ScriptedTractionCutOffRelay).GetField("Script", BindingFlags.Instance | BindingFlags.NonPublic);
                        TractionCutOffRelay script = (TractionCutOffRelay)scriptField.GetValue(GetRelay(playback));
                        Action<TrainEvent> signal = script.SignalEvent;
                        script.SignalEvent = evt =>
                        {
                            Assert.AreNotEqual(TrainEvent.CircuitBreakerClosed, evt, "A retained closed relay must not report a new closure.");
                            signal(evt);
                        };
                    }
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    return GetRelay(playback);
                }

                static ScriptedTractionCutOffRelay GetRelay(Simulation simulator) =>
                    ((ScriptedDieselPowerSupply)simulator.PlayerLocomotive.LocomotivePowerSupply).TractionCutOffRelay;
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("2s", false, null)]
        [DataRow("2s", true, "settled traction cut-off relay")]
        [DataRow("1e100s", false, "valid diesel relay closing deadline")]
        public async Task AutomaticDieselRelayKeepsClosingDeadlineAcrossJournalHandoffAsync(string closingDelay, bool overspeedMonitor, string rejection)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AutomaticDieselRelayKeepsClosingDeadlineAcrossJournalHandoffAsync), [closingDelay, overspeedMonitor, rejection], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-automatic-relay-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                string engineDefinition = $"ORTSTractionCutOffRelayClosingDelay ( {closingDelay} )";
                if (overspeedMonitor)
                    engineDefinition += " OverspeedMonitor ( MonitoringDeviceAppliesCutsPower ( 1 ) )";
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, TractionSwitchDevice.None,
                    !overspeedMonitor, false, 0, null, string.Empty, engineDefinition).ConfigureAwait(false);
                ScriptedDieselPowerSupply supply = GetSupply(live);
                Assert.AreEqual(TractionCutOffRelayState.Open, supply.TractionCutOffRelay.State);
                Guid sessionId = Guid.NewGuid();
                ProfileSelectionsModel selections = StartupSelections(live);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                live.Update(0.125);
                Assert.AreEqual(TractionCutOffRelayState.Closing, supply.TractionCutOffRelay.State);
                live.Update(0.125);
                double timerStart = live.GameTime;
                live.Update(0.75);
                if (rejection != null)
                {
                    InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                    Assert.Contains(rejection, error.Message);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.IsFalse(File.Exists(successor.BaselinePath));
                    return;
                }

                Guid handoff = Guid.NewGuid();
                string savePath = Path.Combine(directory.FullName, "relay-handoff.save");
                GameSaveState checkpoint = new GameSaveState
                {
                    Path = live.PathName,
                    InitialLocation = live.InitialLocation,
                    GameTime = live.GameTime,
                    ProfileSelections = selections,
                    SimulatorSaveState = await live.Snapshot().ConfigureAwait(false),
                    ViewerSaveState = new ViewerSaveState
                    {
                        PlayerTrainIndex = live.Trains.IndexOf(live.OriginalPlayerTrain),
                        PlayerLocomotiveIndex = live.OriginalPlayerTrain.Cars.IndexOf(live.PlayerLocomotive),
                    },
                };
                byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(savePath, checkpoint, token).ConfigureAwait(false);
                await GameSaveFile.PublishMarkerTimelineLinkAsync(savePath, sessionId, handoff, digest, token).ConfigureAwait(false);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(handoff));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Update(1.125);
                Assert.AreEqual(timerStart + 1.875, live.GameTime);
                Assert.AreEqual(TractionCutOffRelayState.Closing, supply.TractionCutOffRelay.State);
                Assert.IsFalse(supply.MainPowerSupplyOn);
                Guid beforeClosure = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(beforeClosure));

                live.Update(0.125);
                Assert.AreEqual(timerStart + 2, live.GameTime);
                Assert.AreEqual(TractionCutOffRelayState.Closed, supply.TractionCutOffRelay.State);
                Assert.IsTrue(supply.MainPowerSupplyOn);
                Guid atClosure = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(atClosure));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    await AssertMarkerAsync(beforeClosure, segment, timerStart + 1.875, TractionCutOffRelayState.Closing, false).ConfigureAwait(false);
                    await AssertMarkerAsync(atClosure, segment, timerStart + 2, TractionCutOffRelayState.Closed, true).ConfigureAwait(false);
                }

                Simulation pinned = await CommandLog.ReplayJournalFromBoundSaveAsync([root, successor], savePath, atClosure, sessionId, (profile, ct) => InitializeRetainedRecoveryAsync(live, profile, ct), token).ConfigureAwait(false);
                Assert.AreEqual(TractionCutOffRelayState.Closing, GetSupply(pinned).TractionCutOffRelay.State);
                await CommandJournalRecovery.AdvanceToMarkerAsync(pinned, token).ConfigureAwait(false);
                Assert.AreEqual(timerStart + 2, pinned.GameTime);
                Assert.AreEqual(TractionCutOffRelayState.Closed, GetSupply(pinned).TractionCutOffRelay.State);
                Assert.IsTrue(GetSupply(pinned).MainPowerSupplyOn);

                async Task AssertMarkerAsync(Guid marker, int segment, double gameTime, TractionCutOffRelayState state, bool mainPower)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    Assert.AreEqual(gameTime, playback.GameTime);
                    Assert.AreEqual(state, GetSupply(playback).TractionCutOffRelay.State);
                    Assert.AreEqual(mainPower, GetSupply(playback).MainPowerSupplyOn);
                }

                static ScriptedDieselPowerSupply GetSupply(Simulation simulator) => (ScriptedDieselPowerSupply)simulator.PlayerLocomotive.LocomotivePowerSupply;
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
        public async Task DieselEngineToggleJournalReplaysFromOriginAndSuccessorAsync(bool manualRelay)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(DieselEngineToggleJournalReplaysFromOriginAndSuccessorAsync), [manualRelay], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-engine-toggle-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) rejected = RetainedPair(directory.FullName, "0003");
            CommandJournalRecording recording = null;
            try
            {
                TractionSwitchDevice device = manualRelay ? TractionSwitchDevice.TractionCutOffRelay : TractionSwitchDevice.None;
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, device).ConfigureAwait(false);
                CreateRefillViewer(live, out Viewer viewer);
                CreatePowerKeyboardViewer(live.PlayerLocomotive, false).RegisterUserCommandHandling();
                DieselEngine engine = GetEngine(live);
                live.Update(0.125);
                live.Update(0.125);
                if (!manualRelay)
                    Assert.AreEqual(TractionCutOffRelayState.Closed, GetDieselRelayState(live));
                Assert.AreEqual(DieselEngineState.Running, engine.State);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.ControlDieselPlayer, KeyEventType.KeyPressed);
                Assert.AreEqual(DieselEngineState.Stopping, engine.State);

                for (int step = 0; step < 240 && engine.State != DieselEngineState.Stopped; step++)
                    live.Update(0.125);
                
                Assert.AreEqual(DieselEngineState.Stopped, engine.State);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.SetCabPlayerPower(PlayerPowerAction.ToggleDieselEngine, () => { });
                Assert.AreEqual(DieselEngineState.Starting, engine.State);
                live.Update(0.125);
                Assert.IsGreaterThan(0f, engine.RealRPM);
                float crankingRpm = engine.RealRPM;
                Guid cranking = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(cranking));
                InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(
                    recording, rejected.JournalPath, rejected.BaselinePath, token)).ConfigureAwait(false);
                Assert.Contains("settled diesel engine", error.Message);
                Assert.IsTrue(recording.RecordingActive);
                for (int step = 0; step < 240 && engine.State != DieselEngineState.Running; step++)
                    live.Update(0.125);
                Assert.AreEqual(DieselEngineState.Running, engine.State);
                live.Update(0.125);
                live.Update(0.125);
                Assert.AreEqual(DieselEngineState.Running, engine.State);
                float runningRpm = engine.RealRPM;
                TractionCutOffRelayState runningRelay = GetDieselRelayState(live);
                Assert.AreEqual(manualRelay ? TractionCutOffRelayState.Open : TractionCutOffRelayState.Closed, runningRelay);
                Guid running = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(running));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    DieselEngine crankingEngine = GetEngine(await ReplayAsync(cranking, segment).ConfigureAwait(false));
                    Assert.AreEqual(DieselEngineState.Starting, crankingEngine.State);
                    Assert.AreEqual(crankingRpm, crankingEngine.RealRPM, 0.00001f);
                    Simulation runningReplay = await ReplayAsync(running, segment).ConfigureAwait(false);
                    DieselEngine runningEngine = GetEngine(runningReplay);
                    Assert.AreEqual(DieselEngineState.Running, runningEngine.State);
                    Assert.AreEqual(runningRpm, runningEngine.RealRPM, 0.00001f);
                    Assert.AreEqual(runningRelay, GetDieselRelayState(runningReplay));
                }

                async Task<Simulation> ReplayAsync(Guid marker, int segment)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    return playback;
                }

                static DieselEngine GetEngine(Simulation simulator) => ((MSTSDieselLocomotive)simulator.PlayerLocomotive).DieselEngines[0];
                static TractionCutOffRelayState GetDieselRelayState(Simulation simulator) => ((ScriptedDieselPowerSupply)simulator.PlayerLocomotive.LocomotivePowerSupply).TractionCutOffRelay.State;
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PantographReplayPreservesInFlightCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(PantographReplayPreservesInFlightCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            Pantograph pantograph = locomotive.Pantographs[1];
            PantographSaveState initial = new PantographSaveState { PantographState = PantographState.Down, Delay = 2 };
            await pantograph.Restore(initial).ConfigureAwait(false);
            double origin = simulator.ClockTime;
            CommandLog log = simulator.Log;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-pantograph-replay-");
            string pathA = Path.Combine(directory.FullName, "panto-A" + FileNameExtensions.ReplayFile);
            string pathB = Path.Combine(directory.FullName, "panto-B" + FileNameExtensions.ReplayFile);
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                TriggerKey(viewer, UserCommand.ControlPantograph1, KeyEventType.KeyPressed);
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                simulator.Update(0.5);
                double clockA = simulator.ClockTime;
                TrainCarSaveState snapshot = await locomotive.Snapshot().ConfigureAwait(false);
                TrainCarSaveState restored = MemoryPackSerializer.Deserialize<TrainCarSaveState>(MemoryPackSerializer.Serialize(snapshot));
                PantographSaveState checkpoint = restored.WagonSaveState.PantographSaveStates[0];
                Assert.AreEqual(PantographState.Raising, checkpoint.PantographState);
                Assert.AreEqual(0.5, checkpoint.Time, 1e-8);
                Assert.AreEqual(2.0, checkpoint.Delay, 1e-8);
                await log.CaptureReplaySave(pathA, clockA).PublishAsync(token).ConfigureAwait(false);

                simulator.Update(0.5);
                CabViewDiscreteRenderer selector = CreateCabPointerControl(viewer, CabViewControlType.Pantograph, CabViewControlStyle.OnOff, out _);
                selector.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                Assert.AreEqual(PantographState.Lowering, pantograph.State);
                simulator.Update(0.25);
                double clockB = simulator.ClockTime;
                await AssertLoweringAsync().ConfigureAwait(false);
                await log.CaptureReplaySave(pathB, clockB).PublishAsync(token).ConfigureAwait(false);

                simulator.ClockTime = origin;
                await pantograph.Restore(initial).ConfigureAwait(false);
                await log.LoadReplayHistoryAsync(pathB, clockB, token).ConfigureAwait(false);
                log.PrepareManualReplay(0);
                ReplayEntry<PantographRequest> raise = Assert.IsInstanceOfType<ReplayEntry<PantographRequest>>(simulator.PendingReplayEntries[0]);
                Assert.AreEqual(1, raise.Payload.Number);
                Assert.IsTrue(raise.Payload.Raised);
                log.BeginReplay(false, 0);
                simulator.Update(clockA - origin);
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                Assert.AreEqual(0.5, (await pantograph.Snapshot().ConfigureAwait(false)).Time, 1e-8);
                simulator.Update(clockB - clockA);
                Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                await AssertLoweringAsync().ConfigureAwait(false);

                simulator.ClockTime = clockA;
                await locomotive.Restore(restored).ConfigureAwait(false);
                Assert.HasCount(restored.WagonSaveState.PantographSaveStates.Count, locomotive.Pantographs);
                pantograph = locomotive.Pantographs[1];
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                Assert.AreEqual(0.5, (await pantograph.Snapshot().ConfigureAwait(false)).Time, 1e-8);
                await log.LoadReplayHistoryAsync(pathB, clockB, token).ConfigureAwait(false);
                int index = log.FindReplayCheckpoint(marker => marker.FileStem == "panto-A");
                Assert.IsGreaterThanOrEqualTo(0, index);
                log.PrepareManualReplay(index + 1);
                Assert.HasCount(2, simulator.PendingReplayEntries);
                ReplayEntry<PantographRequest> lower = Assert.IsInstanceOfType<ReplayEntry<PantographRequest>>(simulator.PendingReplayEntries[0]);
                Assert.AreEqual(1, lower.Payload.Number);
                Assert.IsFalse(lower.Payload.Raised);
                log.BeginReplay(false, 0);
                simulator.Update(clockB - clockA);
                Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                await AssertLoweringAsync().ConfigureAwait(false);
            }
            finally
            {
                locomotiveViewer.UnregisterUserCommandHandling();
                File.Delete(pathA);
                File.Delete(pathB);
                directory.Delete();
            }

            async Task AssertLoweringAsync()
            {
                PantographSaveState state = await pantograph.Snapshot().ConfigureAwait(false);
                Assert.AreEqual(PantographState.Lowering, state.PantographState);
                Assert.AreEqual(0.75, state.Time, 1e-8);
                Assert.AreEqual(PantographState.Down, locomotive.Pantographs[2].State);
            }
        }

        [TestMethod]
        public async Task PantographJournalReplaysInFlightFromOriginAndSuccessorAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(PantographJournalReplaysInFlightFromOriginAndSuccessorAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-pantograph-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName).ConfigureAwait(false);
                CreateRefillViewer(live, out Viewer viewer).RegisterUserCommandHandling();
                Pantograph pantograph = live.PlayerLocomotive.Pantographs[1];
                await pantograph.Restore(new PantographSaveState { PantographState = PantographState.Down, Delay = 2 }).ConfigureAwait(false);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.ControlPantograph1, KeyEventType.KeyPressed);
                live.Update(0.5);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid raising = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(raising));
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                CabViewDiscreteRenderer selector = CreateCabPointerControl(viewer, CabViewControlType.Pantograph, CabViewControlStyle.OnOff, out _);
                selector.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                Guid lowering = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(lowering));
                Assert.AreEqual(PantographState.Lowering, pantograph.State);
                live.Update(0.25);
                Guid advanced = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(advanced));
                Assert.AreEqual(PantographState.Lowering, pantograph.State);
                Assert.AreEqual(0.25, (await pantograph.Snapshot().ConfigureAwait(false)).Time, 1e-8);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    await AssertMarkerAsync(raising, segment, PantographState.Raising, 0.5).ConfigureAwait(false);
                    await AssertMarkerAsync(lowering, segment, PantographState.Lowering, 0.5).ConfigureAwait(false);
                    await AssertMarkerAsync(advanced, segment, PantographState.Lowering, 0.25).ConfigureAwait(false);
                }

                async Task AssertMarkerAsync(Guid marker, int segment, PantographState state, double time)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    PantographSaveState restored = await playback.PlayerLocomotive.Pantographs[1].Snapshot().ConfigureAwait(false);
                    Assert.AreEqual(state, restored.PantographState);
                    Assert.AreEqual(time, restored.Time, 1e-8);
                    Assert.AreEqual(PantographState.Down, playback.PlayerLocomotive.Pantographs[2].State);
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
        public async Task AdhesionViewerKeysReplayAndResumeWithoutChangingProfileAsync(bool exploreActivity)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AdhesionViewerKeysReplayAndResumeWithoutChangingProfileAsync), [exploreActivity], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-adhesion-viewer-input-");
            CommandJournalRecording recording = null;
            try
            {
                string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
                string profileName = "AdhesionVerifier" + Guid.NewGuid().ToString("N");
                Simulation simulator = exploreActivity ? await CreateExploreActivityAsync().ConfigureAwait(false)
                    : await CreateExploreAsync(false, false, false, Path.Combine(dataRoot, "NativeContent"), TractionSwitchDevice.None, false, false, 3, profileName).ConfigureAwait(false);
                simulator.UserSettings.AdvancedAdhesion = false;
                simulator.UserSettings.SimplifiedControls = false;
                if (!exploreActivity)
                    await PersistVerifierExploreProfileAsync(simulator, dataRoot, token).ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(simulator) with
                {
                    ActivityType = exploreActivity ? ActivityType.ExploreActivity : ActivityType.Explorer,
                };
                MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
                locomotiveViewer.RegisterUserCommandHandling();
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
                (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
                Guid session = Guid.NewGuid();
                recording = await simulator.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    session, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                simulator.Update(0.125);
                double actionClock = simulator.ClockTime;
                recording = await simulator.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                locomotive.SetThrottleValue(0.5f);
                Guid beforeReset = Mark();
                TriggerKey(viewer, UserCommand.DebugResetWheelSlip, KeyEventType.KeyPressed);
                Assert.AreEqual(0f, locomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(simulator.GameTime, locomotive.LocomotiveAxle.ResetTime);
                Guid afterReset = Mark();

                locomotive.SetThrottleValue(0.25f);
                TriggerKey(viewer, UserCommand.DebugToggleAdvancedAdhesion, KeyEventType.KeyPressed);
                Assert.IsTrue(simulator.AdvancedAdhesionEnabled);
                Assert.IsFalse(simulator.UserSettings.AdvancedAdhesion);
                Assert.AreEqual(0f, locomotive.ThrottleController.CurrentValue);
                Guid afterToggle = Mark();
                simulator.Update(0.125);
                Assert.IsTrue(locomotive.AdvancedAdhesionModel);
                Guid afterUpdate = Mark();

                string savePath = Path.Combine(directory.FullName, "adhesion" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(savePath, new GameSaveState
                {
                    Path = simulator.PathName,
                    InitialLocation = simulator.InitialLocation,
                    ProfileSelections = selections,
                    ViewerSaveState = new ViewerSaveState { PlayerTrainIndex = simulator.Trains.IndexOf(locomotive.Train), PlayerLocomotiveIndex = 0 },
                    SimulatorSaveState = await simulator.Snapshot().ConfigureAwait(false),
                }, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => simulator.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                TriggerKey(viewer, UserCommand.DebugToggleAdvancedAdhesion, KeyEventType.KeyPressed);
                simulator.Update(0.125);
                Assert.IsFalse(locomotive.AdvancedAdhesionModel);
                Guid backToSimple = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation before = await Replay(beforeReset, 1).ConfigureAwait(false);
                Assert.AreEqual(0.5f, before.PlayerLocomotive.ThrottleController.CurrentValue);
                Simulation reset = await Replay(afterReset, 1).ConfigureAwait(false);
                Assert.AreEqual(before.ClockTime, reset.ClockTime);
                Assert.AreEqual(0f, reset.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(reset.GameTime, reset.PlayerLocomotive.LocomotiveAxle.ResetTime);
                Assert.IsFalse(reset.AdvancedAdhesionEnabled);
                Assert.IsNull(reset.Log.JournalAdhesionLimitationClock);
                Simulation toggle = await Replay(afterToggle, 1).ConfigureAwait(false);
                Assert.AreEqual(reset.ClockTime, toggle.ClockTime);
                Assert.IsTrue(toggle.AdvancedAdhesionEnabled);
                Assert.AreEqual(0f, toggle.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(actionClock, toggle.Log.JournalAdhesionLimitationClock);
                Simulation updated = await Replay(afterUpdate, 1).ConfigureAwait(false);
                Assert.IsTrue(updated.PlayerLocomotive.AdvancedAdhesionModel);
                foreach (int start in new[] { 1, 2 })
                {
                    Simulation simple = await Replay(backToSimple, start).ConfigureAwait(false);
                    Assert.IsFalse(simple.AdvancedAdhesionEnabled);
                    Assert.IsFalse(simple.PlayerLocomotive.AdvancedAdhesionModel);
                    Assert.AreEqual(actionClock, simple.Log.JournalAdhesionLimitationClock);
                }

                Simulation equalCut = await Recover(0.25).ConfigureAwait(false);
                Assert.AreEqual(actionClock, equalCut.ClockTime);
                Assert.IsFalse(equalCut.AdvancedAdhesionEnabled);
                Assert.IsNull(equalCut.Log.JournalAdhesionLimitationClock);
                Simulation laterCut = await Recover(0.125).ConfigureAwait(false);
                Assert.AreEqual(actionClock + 0.125, laterCut.ClockTime);
                Assert.IsTrue(laterCut.AdvancedAdhesionEnabled);
                Assert.AreEqual(actionClock, laterCut.Log.JournalAdhesionLimitationClock);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => laterCut.Log.BranchRecoveredCommandJournalAsync(refused.JournalPath, refused.BaselinePath, Guid.NewGuid(), token)).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                laterCut.Log.TakeOverReplay();
                Assert.IsFalse(laterCut.Log.ReplayOwnsInput);

                if (!exploreActivity)
                {
                    VerifierProcessResult strict = await RunVerifierAsync(ResolveVerifierExecutable(), dataRoot, directory.FullName, directory.FullName,
                        0.125, actionClock + 0.125, 0, false, profileName, token).ConfigureAwait(false);
                    AssertVerifierResult(strict, 1, actionClock + 0.125, 0, false, 0.125, ["adhesionFidelity"]);
                    using (JsonDocument result = JsonDocument.Parse(strict.StandardOutput))
                        Assert.AreEqual(actionClock, result.RootElement.GetProperty("adhesionLimitationClock").GetDouble());
                }

                File.Delete(root.JournalPath);
                File.Delete(successor.JournalPath);
                GameSaveState saved = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                Simulation resumed = await Initialize(saved.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Path, saved.InitialLocation);
                await resumed.Restore(saved.SimulatorSaveState).ConfigureAwait(false);
                Assert.IsTrue(resumed.AdvancedAdhesionEnabled);
                Assert.IsFalse(resumed.UserSettings.AdvancedAdhesion);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(simulator.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task<Simulation> Recover(double margin)
                {
                    (Simulation recovered, bool incompleteTail) = await CommandLog.RecoverCommandJournalAsync([root, successor], margin, Initialize, token).ConfigureAwait(false);
                    Assert.IsFalse(incompleteTail);
                    await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                    return recovered;
                }

                async Task<Simulation> Replay(Guid marker, int start)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, session, start, Initialize, token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return replay;
                }

                async Task<Simulation> Initialize(ProfileSelectionsModel persisted, CancellationToken cancellationToken)
                {
                    if (!exploreActivity)
                        return await InitializeRetainedRecoveryAsync(simulator, persisted, cancellationToken).ConfigureAwait(false);
                    Simulation fresh = await Simulation.CreateAsync(simulator.UserSettings, simulator.RouteModel, cancellationToken).ConfigureAwait(false);
                    fresh.SetExploreThroughActivity(simulator.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(persisted.WagonSetId),
                        persisted.StartTime.ToTimeSpan(), persisted.Season, persisted.Weather);
                    fresh.GamePaused = false;
                    return fresh;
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
        public async Task SharedUnsupportedViewerPathStopsJournalBeforeWeatherOrCruiseMutationAsync(bool exploreActivity)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SharedUnsupportedViewerPathStopsJournalBeforeWeatherOrCruiseMutationAsync), [exploreActivity], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-unsupported-viewer-helper-");
            CommandJournalRecording recording = null;
            try
            {
                Simulation simulator = exploreActivity ? await CreateExploreActivityAsync().ConfigureAwait(false) : await CreateExploreAsync().ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(simulator) with
                {
                    ActivityType = exploreActivity ? ActivityType.ExploreActivity : ActivityType.Explorer,
                };
                CreateRefillViewer(simulator, out Viewer viewer);
                string journalPath = Path.Combine(directory.FullName, "0001.journal");
                recording = await simulator.Log.StartRecoverableCommandJournalRecordingAsync(journalPath,
                    Path.ChangeExtension(journalPath, ".baseline"), Guid.NewGuid(), Guid.NewGuid(), selections, TestContext.CancellationToken).ConfigureAwait(false);
                bool mutationApplied = false;

                viewer.ApplyUnsupportedSimulationCommand(exploreActivity ? "DebugWeatherChange" : "ControlCruiseControlModeIncrease", () =>
                {
                    Assert.IsTrue(recording.RecordingFailed, "The journal must fail before the unsupported mutation is applied.");
                    mutationApplied = true;
                });

                Assert.IsTrue(mutationApplied);
                Assert.IsTrue(recording.RecordingFailed);
                Assert.IsFalse(simulator.Log.CaptureJournalSaveMarker(Guid.NewGuid()));
                Assert.IsNotNull(await simulator.Snapshot().ConfigureAwait(false));
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task MirrorsAndCabRadioStayLiveWithoutChangingReplayOrJournalAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MirrorsAndCabRadioStayLiveWithoutChangingReplayOrJournalAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            CabViewDiscreteRenderer mirrors = CreateCabPointerControl(viewer, CabViewControlType.Orts_Mirros, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer radio = CreateCabPointerControl(viewer, CabViewControlType.Cab_Radio, CabViewControlStyle.OnOff, out _);
            List<TrainEvent> soundEvents = new List<TrainEvent>();
            locomotive.OnCarSound += (_, args) => soundEvents.Add(args.SoundEvent);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-presentation-controls-");
            string journalPath = Path.Combine(directory.FullName, "controls.journal");
            string replayPath = Path.Combine(directory.FullName, "controls" + FileNameExtensions.ReplayFile);
            Guid baseline = Guid.NewGuid();
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                simulator.GamePaused = true;
                CommandJournalRecording recording = await simulator.Log.StartCommandJournalRecordingAsync(journalPath, Guid.NewGuid(), baseline, TestContext.CancellationToken).ConfigureAwait(false);
                CommandJournalDrainResult drain;
                try
                {
                    simulator.Update(0);
                    simulator.GamePaused = false;
                    ToggleByKeyboard();
                    Assert.IsTrue(locomotive.MirrorOpen);
                    Assert.IsTrue(locomotive.CabRadioOn);
                    Assert.IsEmpty(simulator.Log.ReplayHistory);
                    locomotive.SetTrainBrakeValue(0.35f);
                    simulator.Update(0.125);
                }
                finally
                {
                    drain = await recording.StopAsync().ConfigureAwait(false);
                }

                Assert.IsTrue(drain.CompletedCleanly);
                Assert.AreEqual(0, drain.UnacknowledgedInputCount);
                await simulator.Log.CaptureReplaySave(replayPath, simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                CommandLog saved = new CommandLog(null);
                await saved.LoadReplayHistoryAsync(replayPath, simulator.ClockTime, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.HasCount(2, saved.ReplayHistory);
                Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(saved.ReplayHistory[0]);
                Assert.IsInstanceOfType<ReplaySaveMarker>(saved.ReplayHistory[1]);

                IReplayEntry suffix = BeginQueuedReplay(simulator);
                int commandCount = simulator.Log.ReplayHistory.Count;
                mirrors.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                radio.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                Assert.IsFalse(locomotive.MirrorOpen);
                Assert.IsFalse(locomotive.CabRadioOn);
                ToggleByKeyboard();
                Assert.IsTrue(locomotive.MirrorOpen);
                Assert.IsTrue(locomotive.CabRadioOn);
                Assert.IsTrue(simulator.Log.ReplayActive);
                Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
                Assert.HasCount(commandCount, simulator.Log.ReplayHistory);
                Assert.AreSequenceEqual(new[] { TrainEvent.MirrorOpen, TrainEvent.CabRadioOn, TrainEvent.MirrorClose, TrainEvent.CabRadioOff, TrainEvent.MirrorOpen, TrainEvent.CabRadioOn }, soundEvents.FindAll(sound => sound is TrainEvent.MirrorOpen or TrainEvent.MirrorClose or TrainEvent.CabRadioOn or TrainEvent.CabRadioOff));

                Simulation recovered = await CreateExploreAsync().ConfigureAwait(false);
                Assert.IsFalse(await JournalOperation<Func<string, Guid, CancellationToken, Task<bool>>>(recovered.Log, "LoadBrakeJournalAsync")(journalPath, baseline, TestContext.CancellationToken).ConfigureAwait(false));
                Func<bool> beginBatch = JournalOperation<Func<bool>>(recovered.Log, "BeginNextBrakeJournalBatch");
                Assert.IsTrue(beginBatch());
                do
                {
                    recovered.Update(0.125);
                } while (beginBatch());
                Assert.AreEqual(0.35f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsFalse(recovered.PlayerLocomotive.MirrorOpen);
                Assert.IsFalse(recovered.PlayerLocomotive.CabRadioOn);
            }
            finally
            {
                locomotiveViewer.UnregisterUserCommandHandling();
                File.Delete(journalPath);
                File.Delete(replayPath);
                directory.Delete();
            }

            ToggleByKeyboard();
            Assert.IsTrue(locomotive.MirrorOpen, "Unregistering the locomotive must remove its mirror binding.");
            Assert.IsTrue(locomotive.CabRadioOn, "Unregistering the locomotive must remove its cab radio binding.");

            void ToggleByKeyboard()
            {
                TriggerKey(viewer, UserCommand.ControlMirror, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlCabRadio, KeyEventType.KeyPressed);
            }
        }

        [TestMethod]
        public async Task CabBrakeDragStopsDeferredReplayBeforeSettingLiveValueAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabBrakeDragStopsDeferredReplayBeforeSettingLiveValueAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.SetTrainBrakeValue(0.2f);
            simulator.PendingReplayEntries.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.ReplayHistory.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);

            Viewer viewer = (Viewer)RuntimeHelpers.GetUninitializedObject(typeof(Viewer));
            typeof(Viewer).GetProperty(nameof(Viewer.Simulator)).SetValue(viewer, simulator);
            CabViewDiscreteRenderer brake = CreateCabPointerControl(viewer, CabViewControlType.Train_Brake, CabViewControlStyle.Not_Sprung, out _);
            float before = locomotive.TrainBrakeController.IntermediateValue;
            int commandCount = simulator.Log.ReplayHistory.Count;
            Vector2 drag = new Vector2(before < 0.5f ? 30 : -30, 0);
            brake.HandleUserInput(GenericButtonEventType.None, Point.Zero, drag);
            brake.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            brake.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            Assert.AreEqual(before, locomotive.TrainBrakeController.IntermediateValue);
            Assert.HasCount(commandCount, simulator.Log.ReplayHistory);

            brake.HandleUserInput(GenericButtonEventType.Down, Point.Zero, drag);
            TrainBrakeCaptureState after = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, after.Completed.Header.EndReason);
            Assert.AreEqual(before, after.Completed.Motion.IntermediateValue, 1e-6f, "Takeover must capture the old handle position, not the live setter's result.");
            Assert.AreEqual(before + drag.X / 100, after.Current.Motion.IntermediateValue, 1e-6f);
            Assert.AreEqual(0f, after.Current.Motion.Direction);
            Assert.HasCount(commandCount + 1, simulator.Log.ReplayHistory);
            Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.ReplayHistory[^1]);
        }

        private static readonly string[] value = new[] { "default" };

        [TestMethod]
        [DataRow(30, 25)]
        [DataRow(50, 5)]
        [DataRow(-50, -5)]
        public async Task CabDisplayAndSubThresholdReverserDragPreserveQueuedReplayAsync(int initialPixels, int additionalPixels)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabDisplayAndSubThresholdReverserDragPreserveQueuedReplayAsync), new object[] { initialPixels, additionalPixels }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            IReplayEntry suffix = BeginQueuedReplay(simulator);
            CabViewDiscreteRenderer gauge = CreateCabPointerControl(viewer, CabViewControlType.Speedometer, CabViewControlStyle.Pressed, out _);
            gauge.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            Assert.IsTrue(simulator.Log.ReplayActive);

            CabRenderer cab = (CabRenderer)RuntimeHelpers.GetUninitializedObject(typeof(CabRenderer));
            typeof(CabRenderer).GetProperty(nameof(CabRenderer.ActiveScreen)).SetValue(cab, value);
            typeof(MSTSLocomotiveViewer).GetProperty(nameof(MSTSLocomotiveViewer.CabRenderer)).SetValue(locomotiveViewer, cab);
            typeof(Viewer).GetField("playerLocomotiveViewer", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, locomotiveViewer);
            CabViewDiscreteRenderer screen = CreateCabPointerControl(viewer, CabViewControlType.Orts_Screen_Select, CabViewControlStyle.Pressed, out CabViewDiscreteControl control);
            typeof(CabViewDiscreteControl).GetProperty(nameof(CabViewDiscreteControl.NewScreens)).SetValue(control, new Collection<CabViewScreenData> { new CabViewScreenData("status", -1) });
            int commandCount = simulator.Log.ReplayHistory.Count;
            screen.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            Assert.AreEqual("status", cab.ActiveScreen[0]);
            screen.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
            Assert.AreEqual("status", cab.ActiveScreen[0]);
            Assert.HasCount(commandCount, simulator.Log.ReplayHistory);
            Assert.IsTrue(simulator.Log.ReplayActive);

            CabViewDiscreteRenderer reverser = CreateCabPointerControl(viewer, CabViewControlType.Direction, CabViewControlStyle.None, out _);
            reverser.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(initialPixels, 0));
            Assert.IsTrue(simulator.Log.ReplayActive, "Travel up to and including half a notch must not issue a command.");
            Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
            Assert.HasCount(commandCount, simulator.Log.ReplayHistory);
            reverser.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(additionalPixels, 0));
            Assert.IsFalse(simulator.Log.ReplayActive, "Two successive drags must accumulate across the threshold exactly once.");
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.HasCount(commandCount + 1, simulator.Log.ReplayHistory);
            ReplayEntry<ReverserRequest> request = Assert.IsInstanceOfType<ReplayEntry<ReverserRequest>>(simulator.Log.ReplayHistory[^1]);
            Assert.AreEqual(initialPixels > 0, request.Payload.Forward);
        }

        private static CabViewDiscreteRenderer CreateCabPointerControl(Viewer viewer, CabViewControlType type, CabViewControlStyle style, out CabViewDiscreteControl control)
        {
            // Only texture loading needs a graphics device. Supply the same input fields read by the 2D and 3D cab handlers.
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            control = (CabViewDiscreteControl)RuntimeHelpers.GetUninitializedObject(typeof(CabViewDiscreteControl));
            typeof(CabViewControl).GetProperty(nameof(CabViewControl.ControlType)).SetValue(control, new ControlType(type, 0));
            typeof(CabViewControl).GetProperty(nameof(CabViewControl.ControlStyle)).SetValue(control, style);
            typeof(CabViewControl).GetField("_bounds", fields).SetValue(control, new Rectangle(0, 0, 100, 100));
            CabViewDiscreteRenderer renderer = (CabViewDiscreteRenderer)RuntimeHelpers.GetUninitializedObject(typeof(CabViewDiscreteRenderer));
            typeof(CabViewControlRenderer).GetField("viewer", fields).SetValue(renderer, viewer);
            typeof(CabViewControlRenderer).GetField("locomotive", fields).SetValue(renderer, viewer.Simulator.PlayerLocomotive);
            typeof(CabViewControlRenderer).GetField("control", fields).SetValue(renderer, control);
            typeof(CabViewDiscreteRenderer).GetField("ControlDiscrete", fields).SetValue(renderer, control);
            return renderer;
        }
    }
}