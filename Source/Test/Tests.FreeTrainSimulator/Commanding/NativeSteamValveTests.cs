using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Simulation.Commanding.Logging;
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
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(Environment.CurrentDirectory, "TestResults", "NativeContent"));
            string engine = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
            await File.WriteAllTextAsync(engine, """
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
                    ORTSSteamLocomotiveType ( Compound )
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
                    EngineControllers ( Regulator ( 0 1 0.1 0 NumNotches ( 0 ) ) )
                )
                """, token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            simulator.SetExplore(await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false), fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            MSTSSteamLocomotive live = Assert.IsInstanceOfType<MSTSSteamLocomotive>(simulator.PlayerLocomotive);
            Assert.AreEqual(SteamEngineType.Compound, live.SteamEngineType);
            float closedEffort = live.MaxTractiveEffortLbf;
            Assert.IsTrue(float.IsFinite(closedEffort));
            Assert.IsGreaterThan(0f, closedEffort);
            AssertValves(live, false, closedEffort);

            CreateRefillViewer(simulator, out Viewer viewer);
            CabViewDiscreteRenderer cocks = CreateCabPointerControl(viewer, CabViewControlType.Cyl_Cocks, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer bypass = CreateCabPointerControl(viewer, CabViewControlType.Orts_Cyl_Comp, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer blowdown = CreateCabPointerControl(viewer, CabViewControlType.Orts_BlowDown_Valve, CabViewControlStyle.OnOff, out _);
            double origin = simulator.ClockTime;
            byte[] baseline = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-steam-valves-");
            try
            {
                ClickValves();
                float openEffort = live.MaxTractiveEffortLbf;
                Assert.IsTrue(float.IsFinite(openEffort));
                Assert.IsGreaterThan(0f, openEffort);
                Assert.AreNotEqual(closedEffort, openEffort);
                AssertValves(live, true, openEffort);
                Assert.HasCount(3, simulator.Log.CommandList);
                byte[] checkpoint = MemoryPackSerializer.Serialize(await simulator.Snapshot().ConfigureAwait(false));
                await simulator.Log.CaptureReplaySave(Path.Combine(directory.FullName, "steam-A.replay"), origin).PublishAsync(token).ConfigureAwait(false);

                simulator.Update(1);
                double end = simulator.ClockTime;
                ClickValves();
                AssertValves(live, false, closedEffort);
                string path = Path.Combine(directory.FullName, "steam-B.replay");
                await simulator.Log.CaptureReplaySave(path, end).PublishAsync(token).ConfigureAwait(false);

                Simulation fromOrigin = await RestoreAsync(baseline).ConfigureAwait(false);
                MSTSSteamLocomotive originLocomotive = (MSTSSteamLocomotive)fromOrigin.PlayerLocomotive;
                AssertValves(originLocomotive, false, closedEffort);
                await fromOrigin.Log.LoadLogAsync(path, end, token).ConfigureAwait(false);
                fromOrigin.Log.PrepareManualReplay(0);
                Assert.HasCount(8, fromOrigin.ReplayCommandList);
                fromOrigin.Log.BeginReplay(false, 0);
                fromOrigin.Update(0);
                AssertValves(originLocomotive, true, openEffort);
                fromOrigin.Update(end - origin);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromOrigin.Log.Status);
                AssertValves(originLocomotive, false, closedEffort);

                Simulation fromSave = await RestoreAsync(checkpoint).ConfigureAwait(false);
                MSTSSteamLocomotive savedLocomotive = (MSTSSteamLocomotive)fromSave.PlayerLocomotive;
                AssertValves(savedLocomotive, true, openEffort);
                await fromSave.Log.LoadLogAsync(path, end, token).ConfigureAwait(false);
                int start = fromSave.Log.FindReplayCheckpoint(marker => marker.FileStem == "steam-A");
                Assert.IsGreaterThanOrEqualTo(0, start);
                fromSave.Log.PrepareManualReplay(start + 1);
                Assert.HasCount(4, fromSave.ReplayCommandList);
                fromSave.Log.BeginReplay(false, 0);
                fromSave.Update(end - origin);
                Assert.AreEqual(ReplayPlaybackState.Complete, fromSave.Log.Status);
                AssertValves(savedLocomotive, false, closedEffort);
            }
            finally
            {
                directory.Delete(recursive: true);
            }

            void ClickValves()
            {
                foreach (CabViewDiscreteRenderer control in new[] { cocks, bypass, blowdown })
                {
                    control.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    control.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                }
            }

            async Task<Simulation> RestoreAsync(byte[] snapshot)
            {
                Simulation restored = await Simulation.CreateAsync(simulator.UserSettings, simulator.RouteModel, token).ConfigureAwait(false);
                restored.BeforeRestore(simulator.PathName, simulator.InitialLocation);
                await restored.Restore(MemoryPackSerializer.Deserialize<SimulatorSaveState>(snapshot)).ConfigureAwait(false);
                restored.PlayerLocomotive = (MSTSLocomotive)restored.OriginalPlayerTrain.Cars[0];
                restored.GamePaused = false;
                return restored;
            }

            static void AssertValves(MSTSSteamLocomotive locomotive, bool open, float effort)
            {
                Assert.AreEqual(open, locomotive.CylinderCocksAreOpen);
                Assert.AreEqual(open, locomotive.CylinderCompoundOn);
                Assert.AreEqual(open, locomotive.BlowdownValveOpen);
                Assert.AreEqual(effort, locomotive.MaxTractiveEffortLbf);
            }
        }
    }
}