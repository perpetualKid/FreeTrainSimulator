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
        public async Task SteamValvesReplayFromOriginAndFreshCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamValvesReplayFromOriginAndFreshCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateSteamExploreAsync(SteamEngineType.Compound, token).ConfigureAwait(false);
            await VerifyValvesAndSwitchesAsync(simulator, token).ConfigureAwait(false);
        }

        private async Task<Simulation> CreateSteamExploreAsync(SteamEngineType engineType, CancellationToken token)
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
                    EngineControllers ( Regulator ( 0 1 0.1 0 NumNotches ( 0 ) ) )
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