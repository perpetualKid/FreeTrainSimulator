using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Online.Operations;

using GetText;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Logging;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private const double ExploreReplayStep = 0.125;
        private const float CheckpointBrake = 0.25f;
        private const float TargetBrake = 0.45f;
        private const float ExploreBrakeTolerance = 0.001f;

        [TestMethod]
        public async Task ExploreTwoSavesResumeAndReplayNativeControlsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreTwoSavesResumeAndReplayNativeControlsAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string dataRoot = RuntimeInfo.UserDataFolder;
            Simulation setup = await CreateExploreAsync(false, true, true, Path.Combine(dataRoot, "NativeContent")).ConfigureAwait(false);
            ContentModel content = await ((ContentModel)null).Setup([(setup.RouteModel.Parent.Name, setup.RouteModel.Parent.ContentPath)], token).ConfigureAwait(false);
            await ContentModelConverter.ConvertContent(content, true, token).ConfigureAwait(false);

            ProfileModel profile = new ProfileModel("ExploreReplay");
            await profile.CreateWithoutActivating(token).ConfigureAwait(false);
            ProfileUserSettingsModel settings = setup.UserSettings with
            {
                Id = profile.Id,
                Name = profile.Name,
                Alerter = true,
                AlerterExternal = false,
                PauseAtStart = false,
                LogFilePath = Path.Combine(dataRoot, "Logs"),
            };
            await profile.UpdateSettingsModel(settings, token).ConfigureAwait(false);
            ProfileSelectionsModel selections = StartupSelections(setup);
            string saveAPath = ExploreSnapshotPath(dataRoot, "explore-A");
            string saveBPath = ExploreSnapshotPath(dataRoot, "explore-B");
            string replayAPath = Path.ChangeExtension(saveAPath, ".replay");
            string replayBPath = Path.ChangeExtension(saveBPath, ".replay");

            Simulation live = await StartExploreReplayScenarioAsync(settings, selections, token).ConfigureAwait(false);
            double origin = live.ClockTime;
            double clockA = origin + 2 * ExploreReplayStep;
            double suffixClock = origin + 3 * ExploreReplayStep;
            double clockB = origin + 5 * ExploreReplayStep;
            Assert.AreEqual(MasterKey.ModeType.Manual, live.PlayerLocomotive.LocomotivePowerSupply.MasterKey.Mode);
            Assert.IsFalse(live.PlayerLocomotive.LocomotivePowerSupply.MasterKey.CommandSwitch);
            Assert.IsFalse(live.PlayerLocomotive.LocomotivePowerSupply.MasterKey.On);
            live.Log.SetMasterKey(true);
            live.Log.SetManualBell(true);
            live.Log.ToggleWaterScoop();
            live.Log.SetSander(true);
            live.Log.SetVacuumExhauster(true);
            SelectHeadlessOutsideFront(live);
            live.PlayerLocomotive.SetTrainBrakeValue(CheckpointBrake);
            AdvanceExploreTo(live, clockA);
            AssertExploreControls(live, clockA, true, CheckpointBrake, "Live A");
            await PublishExploreSaveAsync(live, selections, saveAPath, token).ConfigureAwait(false);

            AdvanceExploreTo(live, suffixClock);
            live.Log.ToggleOdometerDirection();
            live.PlayerLocomotive.SetTrainBrakeValue(TargetBrake);
            live.Log.SetManualBell(false);
            live.Log.ToggleWaterScoop();
            live.Log.SetSander(false);
            live.Log.SetVacuumExhauster(false);
            AdvanceExploreTo(live, clockB);
            AssertExploreControls(live, clockB, false, TargetBrake, "Live B");
            await PublishExploreSaveAsync(live, selections, saveBPath, token).ConfigureAwait(false);
            AssertExploreMarker(live.Log.CommandList[^1], "explore-B", clockB);

            Assert.IsTrue(File.Exists(saveAPath));
            Assert.IsTrue(File.Exists(saveBPath));
            Assert.IsTrue(File.Exists(replayAPath));
            Assert.IsTrue(File.Exists(replayBPath));
            GameSaveState saveA = await GameSaveState.FromFile<GameSaveState>(saveAPath, token).ConfigureAwait(false);
            GameSaveState saveB = await GameSaveState.FromFile<GameSaveState>(saveBPath, token).ConfigureAwait(false);
            CommandLog historyA = new CommandLog(null);
            await historyA.LoadLogAsync(replayAPath, saveA.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
            AssertExploreMarker(historyA.CommandList[^1], "explore-A", clockA);
            Assert.DoesNotContain(entry => entry is CameraCommand, historyA.CommandList);
            Assert.IsTrue(Assert.IsInstanceOfType<ReplayEntry<ManualBellRequest>>(historyA.CommandList[1]).Payload.Enabled);
            Assert.IsTrue(Assert.IsInstanceOfType<ReplayEntry<WaterScoopRequest>>(historyA.CommandList[2]).Payload.Lowered);

            Simulation resumed = await RestoreExploreSaveAsync(settings, saveB, token).ConfigureAwait(false);
            await resumed.Log.LoadLogAsync(replayBPath, saveB.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
            AssertExploreMarker(resumed.Log.CommandList[^1], "explore-B", clockB);
            AssertExploreControls(resumed, clockB, false, TargetBrake, "Resume B");

            Simulation fromOrigin = await StartExploreReplayScenarioAsync(settings, saveB.ProfileSelections, token).ConfigureAwait(false);
            Assert.IsFalse(fromOrigin.PlayerLocomotive.LocomotivePowerSupply.MasterKey.CommandSwitch);
            Assert.IsFalse(fromOrigin.PlayerLocomotive.LocomotivePowerSupply.MasterKey.On);
            await fromOrigin.Log.LoadLogAsync(replayBPath, saveB.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
            fromOrigin.Log.PrepareManualReplay(0);
            Assert.Contains(entry => entry is ReplayEntry<MasterKeyRequest>, fromOrigin.ReplayCommandList);
            Assert.DoesNotContain(entry => entry is CameraCommand, fromOrigin.ReplayCommandList);
            fromOrigin.Log.BeginReplay(false, 0);
            AdvanceExploreTo(fromOrigin, clockA);
            AssertExploreControls(fromOrigin, clockA, true, CheckpointBrake, "Origin replay at A");
            AssertExplorePlayback(fromOrigin, clockB, "Replay from origin");

            await ReplayExploreFromCheckpointAsync(settings, false).ConfigureAwait(false);

            ProfileUserSettingsModel restrictedSettings = settings with { Alerter = true, AlerterExternal = true };
            Simulation snapshotOnly = await RestoreExploreSaveAsync(restrictedSettings, saveB, token).ConfigureAwait(false);
            Assert.IsEmpty(snapshotOnly.Log.CommandList, "Snapshot-only Resume must not require a companion.");
            AssertExploreControls(snapshotOnly, clockB, false, TargetBrake, "Snapshot-only Resume B with external alerter");
            await snapshotOnly.Log.LoadLogAsync(replayBPath, saveB.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
            AssertExploreMarker(snapshotOnly.Log.CommandList[^1], "explore-B", clockB);
            AssertExploreControls(snapshotOnly, clockB, false, TargetBrake, "Resume B after loading restricted history");

            Simulation restrictedOrigin = await StartExploreReplayScenarioAsync(restrictedSettings, saveB.ProfileSelections, token).ConfigureAwait(false);
            await restrictedOrigin.Log.LoadLogAsync(replayBPath, saveB.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
            AssertExternalAlerterRejectsReplay(restrictedOrigin, 0);
            await ReplayExploreFromCheckpointAsync(restrictedSettings, true).ConfigureAwait(false);

            Simulation automaticBell = await StartExploreReplayScenarioAsync(settings, selections, token).ConfigureAwait(false);
            MSTSLocomotive automaticBellTarget = automaticBell.PlayerLocomotive;
            typeof(MSTSLocomotive).GetProperty(nameof(MSTSLocomotive.DoesHornTriggerBell)).SetValue(automaticBellTarget, true);
            automaticBellTarget.ManualHorn = true;
            AdvanceExploreTo(automaticBell, origin + ExploreReplayStep);
            Assert.IsTrue(automaticBellTarget.Bell);
            Assert.AreEqual(SoundState.ContinuousSound, automaticBellTarget.BellState);
            Assert.IsFalse(automaticBellTarget.ManualBell);
            Assert.DoesNotContain(entry => entry is ReplayEntry<ManualBellRequest>, automaticBell.Log.CommandList);

            async Task ReplayExploreFromCheckpointAsync(ProfileUserSettingsModel replaySettings, bool expectRejection)
            {
                CommandLog log = new CommandLog(null);
                await log.LoadLogAsync(replayBPath, saveB.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
                int checkpoint = log.FindReplayCheckpoint(marker => File.Exists(ExploreSnapshotPath(dataRoot, marker.FileStem)));
                Assert.IsGreaterThanOrEqualTo(0, checkpoint, "Replay From Save must find A, not fall back to the origin.");
                ReplaySaveMarker marker = AssertExploreMarker(log.CommandList[checkpoint], "explore-A", clockA);
                GameSaveState previous = await GameSaveState.FromFile<GameSaveState>(ExploreSnapshotPath(dataRoot, marker.FileStem), token).ConfigureAwait(false);
                Assert.AreEqual(marker.ClockTime, previous.SimulatorSaveState.ClockTime);
                Simulation fromSave = await RestoreExploreSaveAsync(replaySettings, previous, token).ConfigureAwait(false);
                AssertExploreControls(fromSave, clockA, true, CheckpointBrake, "Restored checkpoint A");
                fromSave.Log = log;
                log.Simulator = fromSave;

                if (expectRejection)
                {
                    AssertExternalAlerterRejectsReplay(fromSave, checkpoint + 1);
                    return;
                }

                log.PrepareManualReplay(checkpoint + 1);
                Assert.Contains(entry => entry is ReplayEntry<MasterKeyRequest>, log.CommandList, "The key request belongs to the retained prefix.");
                Assert.HasCount(7, fromSave.ReplayCommandList, "Only the requests after A and the terminal marker may be replayed.");
                ReplayEntry<OdometerDirection> direction = Assert.IsInstanceOfType<ReplayEntry<OdometerDirection>>(fromSave.ReplayCommandList[0]);
                ReplayEntry<TrainBrakeValue> brake = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(fromSave.ReplayCommandList[1]);
                Assert.AreEqual(suffixClock, direction.ClockTime, "Odometer command clock");
                Assert.AreEqual(suffixClock, brake.ClockTime, "Train-brake command clock");
                Assert.IsFalse(direction.Payload.CountingUp);
                Assert.AreEqual(TargetBrake, brake.Payload.Value, ExploreBrakeTolerance);
                ReplayEntry<ManualBellRequest> bell = Assert.IsInstanceOfType<ReplayEntry<ManualBellRequest>>(fromSave.ReplayCommandList[2]);
                ReplayEntry<WaterScoopRequest> scoop = Assert.IsInstanceOfType<ReplayEntry<WaterScoopRequest>>(fromSave.ReplayCommandList[3]);
                Assert.AreEqual(suffixClock, bell.ClockTime, "Bell command clock");
                Assert.AreEqual(suffixClock, scoop.ClockTime, "Scoop command clock");
                Assert.IsFalse(bell.Payload.Enabled);
                Assert.IsFalse(scoop.Payload.Lowered);
                Assert.IsFalse(Assert.IsInstanceOfType<ReplayEntry<SanderRequest>>(fromSave.ReplayCommandList[4]).Payload.Enabled);
                Assert.IsFalse(Assert.IsInstanceOfType<ReplayEntry<VacuumExhausterRequest>>(fromSave.ReplayCommandList[5]).Payload.Enabled);
                int bellOnEvents = 0;
                fromSave.PlayerLocomotive.OnCarSound += (_, args) =>
                {
                    if (args.SoundEvent == TrainEvent.BellOn)
                        bellOnEvents++;
                };
                log.BeginReplay(false, 0);
                AdvanceExploreTo(fromSave, suffixClock);
                Assert.AreEqual(1, bellOnEvents, "The restored bell must signal once after sound listeners attach, before the off request.");
                AssertExplorePlayback(fromSave, clockB, "Replay From Save");
            }
        }

        private static string ExploreSnapshotPath(string root, string stem) => Path.Combine(root, stem + FileNameExtensions.SaveFile);

        private static async Task PublishExploreSaveAsync(Simulation simulator, ProfileSelectionsModel selections, string path, CancellationToken token)
        {
            // Capture the simulator portion of the desktop save at the same boundary as its companion.
            GameSaveState state = new GameSaveState
            {
                Route = simulator.RouteModel.Id,
                Path = simulator.PathName,
                InitialLocation = simulator.InitialLocation,
                PlayerLocation = simulator.OriginalPlayerTrain.FrontLocation,
                GameTime = simulator.GameTime,
                ProfileSelections = selections,
                ViewerSaveState = new ViewerSaveState
                {
                    PlayerTrainIndex = simulator.Trains.IndexOf(simulator.OriginalPlayerTrain),
                    PlayerLocomotiveIndex = simulator.OriginalPlayerTrain.Cars.IndexOf(simulator.PlayerLocomotive),
                },
                SimulatorSaveState = await simulator.Snapshot().ConfigureAwait(false),
            };
            PendingReplaySave replay = simulator.Log.CaptureReplaySave(Path.ChangeExtension(path, ".replay"), state.SimulatorSaveState.ClockTime);
            await GameSaveState.ToFile(path, state, token).ConfigureAwait(false);
            await replay.PublishAsync(token).ConfigureAwait(false);
        }

        private static async Task<Simulation> StartExploreReplayScenarioAsync(ProfileUserSettingsModel settings, ProfileSelectionsModel selections, CancellationToken token)
        {
            Simulation simulator = await ScenarioSimulatorFactory.CreateAsync(settings, selections, token).ConfigureAwait(false);
            simulator.Start(token);
            return simulator;
        }

        private static async Task<Simulation> RestoreExploreSaveAsync(ProfileUserSettingsModel settings, GameSaveState state, CancellationToken token)
        {
            Simulation simulator = await ScenarioSimulatorFactory.CreateAsync(settings, state.ProfileSelections, token).ConfigureAwait(false);
            simulator.BeforeRestore(state.Path, state.InitialLocation);
            await simulator.Restore(state.SimulatorSaveState).ConfigureAwait(false);
            // Explore's driven cab is identified by Viewer.Restore, not necessarily by a saved train lead index.
            simulator.PlayerLocomotive = (MSTSLocomotive)simulator.Trains[state.ViewerSaveState.PlayerTrainIndex].Cars[state.ViewerSaveState.PlayerLocomotiveIndex];
            return simulator;
        }

        private static void AssertExploreControls(Simulation simulator, double clock, bool odometerUp, float brake, string phase)
        {
            Assert.AreEqual(clock, simulator.ClockTime, $"{phase}: clock");
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            MasterKey key = locomotive.LocomotivePowerSupply.MasterKey;
            Assert.IsTrue(key.CommandSwitch, $"{phase}: master-key switch");
            Assert.IsTrue(key.On, $"{phase}: energized master key");
            bool countingUp = (bool)typeof(MSTSLocomotive).GetProperty("OdometerCountingUp", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(locomotive);
            Assert.AreEqual(odometerUp, countingUp, $"{phase}: odometer direction");
            Assert.AreEqual(odometerUp, locomotive.ManualBell, $"{phase}: manual bell request");
            Assert.AreEqual(odometerUp, locomotive.Bell, $"{phase}: sounding bell");
            Assert.AreEqual(odometerUp ? SoundState.Sound : SoundState.Stopped, locomotive.BellState, $"{phase}: native bell state");
            Assert.AreEqual(odometerUp, locomotive.WaterScoopDown, $"{phase}: water-scoop switch");
            Assert.AreEqual(odometerUp, locomotive.IsWaterScoopDown, $"{phase}: water-scoop refill flag");
            Assert.IsTrue(locomotive.FastVacuumExhausterFitted, $"{phase}: fixture has a fast vacuum exhauster");
            Assert.AreEqual(odometerUp, locomotive.Sander, $"{phase}: train sanding");
            Assert.AreEqual(odometerUp, locomotive.VacuumExhausterPressed, $"{phase}: fast vacuum exhauster request");
            Assert.AreEqual(brake, locomotive.TrainBrakeController.CurrentValue, ExploreBrakeTolerance, $"{phase}: raw train brake");
            Assert.AreEqual(0f, locomotive.TrainBrakeController.UpdateValue, $"{phase}: settled train brake");
        }

        private static ReplaySaveMarker AssertExploreMarker(IReplayEntry entry, string stem, double clock)
        {
            ReplaySaveMarker marker = Assert.IsInstanceOfType<ReplaySaveMarker>(entry);
            Assert.AreEqual(stem, marker.FileStem);
            Assert.AreEqual(clock, marker.ClockTime);
            return marker;
        }

        private static void AssertExplorePlayback(Simulation simulator, double clock, string phase)
        {
            AssertExploreMarker(simulator.ReplayCommandList[^1], "explore-B", clock);
            AdvanceExploreTo(simulator, clock);
            Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status, phase);
            Assert.IsEmpty(simulator.ReplayCommandList, phase);
            AssertExploreMarker(simulator.Log.CommandList[^1], "explore-B", clock);
            AssertExploreControls(simulator, clock, false, TargetBrake, phase);
        }

        private static void AdvanceExploreTo(Simulation simulator, double clock)
        {
            int steps = (int)((clock - simulator.ClockTime) / ExploreReplayStep);
            for (int step = 0; step < steps; step++)
                simulator.Update(ExploreReplayStep, ReplayWaitMode.Accelerated);
            Assert.AreEqual(clock, simulator.ClockTime);
        }

        private static void AssertExternalAlerterRejectsReplay(Simulation simulator, int startIndex)
        {
            InvalidDataException error = Assert.ThrowsExactly<InvalidDataException>(() => simulator.Log.PrepareManualReplay(startIndex));
            Assert.Contains("requires the external alerter to be disabled", error.Message);
            Assert.IsEmpty(simulator.ReplayCommandList);
        }

        private static void SelectHeadlessOutsideFront(Simulation simulator)
        {
            Viewer viewer = (Viewer)RuntimeHelpers.GetUninitializedObject(typeof(Viewer));
            typeof(Viewer).GetProperty(nameof(Viewer.Simulator)).SetValue(viewer, simulator);
            typeof(Viewer).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, simulator.UserSettings);
            typeof(Viewer).GetProperty(nameof(Viewer.Catalog)).SetValue(null, CatalogManager.Catalog);
            typeof(Viewer).GetProperty(nameof(Viewer.SelectedTrain)).SetValue(viewer, simulator.OriginalPlayerTrain);
            typeof(Viewer).GetField("<UserCommandController>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, new UserCommandController<UserCommand>());
            PropertyInfo renderProcess = typeof(Viewer).GetProperty("RenderProcess", BindingFlags.Instance | BindingFlags.NonPublic);
            object display = RuntimeHelpers.GetUninitializedObject(renderProcess.PropertyType);
            renderProcess.PropertyType.GetProperty("DisplaySize").SetValue(display, new Point(800, 600));
            renderProcess.SetValue(viewer, display);
            typeof(Viewer).GetProperty(nameof(Viewer.FrontCamera)).SetValue(viewer, new HeadlessFrontCamera(viewer));
            UseCameraCommand.Receiver = viewer;
            try
            {
                UseFrontCameraCommand command = new UseFrontCameraCommand(simulator.Log);
                Assert.AreSame(viewer.FrontCamera, viewer.Camera);
                Assert.AreSame(command, simulator.Log.CommandList[^1]);
            }
            finally
            {
                UseCameraCommand.Receiver = null;
            }
        }

        private sealed class HeadlessFrontCamera(Viewer viewer) : TrackingCamera(viewer, true)
        {
            // Activation is real; the per-frame update requires the desktop world and OpenAL listener.
            public override void Update(in ElapsedTime elapsedTime) { }
        }
    }
}