using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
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
        public async Task AuthoredActivityJournalReplaysBrakeControlsAsync(bool notchedDynamicBrake)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AuthoredActivityJournalReplaysBrakeControlsAsync),
                [notchedDynamicBrake], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-activity-brakes-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            CommandJournalRecording recording = null;
            try
            {
                SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(directory.FullName, "Content"));
                string enginePath = Path.Combine(fixture.ContentRoot, "Trains", "Trainset", "BridgeEngine", "BridgeEngine.eng");
                string engine = await File.ReadAllTextAsync(enginePath, token).ConfigureAwait(false);
                string dynamicNotches = notchedDynamicBrake
                    ? "4 Notch ( 0 0 Dummy ) Notch ( 0.25 0 Dummy ) Notch ( 0.5 0 Dummy ) Notch ( 1 0 Dummy )"
                    : "1 Notch ( 0 1 Dummy )";
                await File.WriteAllTextAsync(enginePath, engine.Replace("MaxDieselLevel ( 100l )", $$"""
                    MaxDieselLevel ( 100l )
                    DynamicBrakesDelayTimeBeforeEngaging ( 0.25s )
                    EngineControllers (
                        Throttle ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 Dummy ) ) )
                        Brake_Engine ( 0 1 0.1 0 NumNotches ( 1 Notch ( 0 1 EngineBrakesControllerReleaseStart ) ) )
                        Brake_Train ( 0 1 0.1 0 NumNotches ( 3
                            Notch ( 0 0 TrainBrakesControllerReleaseStart )
                            Notch ( 0.1 1 TrainBrakesControllerApplyStart )
                            Notch ( 1 0 TrainBrakesControllerEmergencyStart ) ) )
                        Brake_Dynamic ( 0 1 0.1 0 NumNotches ( {{dynamicNotches}} ) )
                    )
                    """, StringComparison.Ordinal), token).ConfigureAwait(false);

                Simulation setup = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
                PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
                const string activityId = "BrakeControls";
                string servicePath = setup.RouteFolder.ServiceFile(activityId);
                string activityPath = setup.RouteFolder.ActivityFile(activityId);
                Directory.CreateDirectory(Path.GetDirectoryName(servicePath));
                Directory.CreateDirectory(Path.GetDirectoryName(activityPath));
                await File.WriteAllTextAsync(servicePath, $"""
                    SIMISA@@@@@@@@@@JINX0v0t______

                    Service_Definition ( Serial ( 1 ) Name ( {activityId} ) Train_Config ( {Path.GetFileNameWithoutExtension(fixture.ConsistFile)} )
                        PathID ( "{path.Id}" ) Efficiency ( 0.9 ) TimeTable ( ) )
                    """, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(activityPath, $"""
                    SIMISA@@@@@@@@@@JINX0a0t______

                    Tr_Activity ( Serial ( 1 )
                        Tr_Activity_Header ( RouteID ( "{setup.RouteModel.Id}" ) Name ( "Brake controls" )
                            PathID ( "{path.Id}" ) StartTime ( 11 0 0 ) )
                        Tr_Activity_File (
                            Player_Service_Definition ( {activityId} Player_Traffic_Definition ( 39600 ) UiD ( 0 ) )
                            Events ( EventCategoryTime ( ID ( 1 ) Name ( Finish ) Activation_Level ( 1 ) Time ( 60 )
                                Outcomes ( ActivitySuccess ( ) ) ) ) ) )
                    """, token).ConfigureAwait(false);

                Assert.IsNotNull(await ((ContentModel)null).Setup([(setup.RouteModel.Parent.Name, setup.RouteModel.Parent.ContentPath)], token).ConfigureAwait(false));
                await ActivityModelImportHandler.ExpandActivityModels(setup.RouteModel, token).ConfigureAwait(false);
                ProfileSelectionsModel selections = new ProfileSelectionsModel
                {
                    ActivityType = ActivityType.Activity,
                    FolderName = setup.RouteModel.Parent.Name,
                    RouteId = setup.RouteModel.Id,
                    ActivityId = activityId,
                    GamePlayAction = GamePlayAction.SingleplayerNewGame,
                };
                ProfileUserSettingsModel settings = setup.UserSettings with { Name = "AuthoredActivityBrakeReplay", PauseAtStart = false };
                Simulation live = await ScenarioSimulatorFactory.CreateAsync(settings, selections, token).ConfigureAwait(false);
                live.Start(token);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), selections, token).ConfigureAwait(false);

                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.HandleLiveEngineBrakeKey(true, true, static () => { });
                live.Update(0.125);
                locomotive.HandleLiveEngineBrakeKey(true, false, static () => { });
                Assert.IsGreaterThan(0f, locomotive.EngineBrakeController.CurrentValue);
                Guid independentKey = Mark();
                float independentKeyValue = locomotive.EngineBrakeController.CurrentValue;
                locomotive.SetEngineBrakeValue(0.6f);
                locomotive.HandleLiveDynamicBrakeKey(true, true, static () => { });
                locomotive.HandleLiveDynamicBrakeKey(true, false, static () => { });
                live.Update(0.5);
                Assert.IsTrue(locomotive.DynamicBrake);
                if (notchedDynamicBrake)
                {
                    locomotive.HandleLiveDynamicBrakeKey(true, true, static () => { });
                    locomotive.HandleLiveDynamicBrakeKey(true, false, static () => { });
                }
                else
                    locomotive.SetDynamicBrakeValue(0.5f);
                Assert.IsGreaterThan(0f, locomotive.DynamicBrakeController.CurrentValue);

                live.Log.SetPlayerTrainBrakePercent(locomotive, 45f);
                Assert.AreEqual(0.45f, locomotive.TrainBrakeController.CurrentValue, 0.001f);
                Guid service = Mark();
                live.Log.SetPlayerTrainBrakePercent(locomotive, 200f);
                Assert.AreEqual(1f, locomotive.TrainBrakeController.CurrentValue);
                SetButtons(true);
                Guid held = Mark();
                SetButtons(false);
                Guid released = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation independentReplay = await ReplayAsync(independentKey).ConfigureAwait(false);
                Assert.AreEqual(independentKeyValue, independentReplay.PlayerLocomotive.EngineBrakeController.CurrentValue);
                Simulation serviceReplay = await ReplayAsync(service).ConfigureAwait(false);
                Assert.AreEqual(0.45f, serviceReplay.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Simulation heldReplay = await ReplayAsync(held).ConfigureAwait(false);
                Assert.AreEqual(locomotive.EngineBrakeController.CurrentValue, heldReplay.PlayerLocomotive.EngineBrakeController.CurrentValue);
                Assert.AreEqual(locomotive.DynamicBrakeController.CurrentValue, heldReplay.PlayerLocomotive.DynamicBrakeController.CurrentValue);
                Assert.AreEqual(1f, heldReplay.PlayerLocomotive.TrainBrakeController.CurrentValue);
                AssertButtons(heldReplay.PlayerLocomotive, true);
                heldReplay.Log.TakeOverReplay();
                AssertButtons(heldReplay.PlayerLocomotive, false);
                Simulation releasedReplay = await ReplayAsync(released).ConfigureAwait(false);
                AssertButtons(releasedReplay.PlayerLocomotive, false);

                void SetButtons(bool pressed)
                {
                    live.Log.SetCabButton(CabButton.BailOff, pressed, CabButtonSource.RailDriver, static () => { });
                    live.Log.SetCabButton(CabButton.QuickRelease, pressed, CabButtonSource.Cab, static () => { });
                    live.Log.SetCabButton(CabButton.Overcharge, pressed, CabButtonSource.Cab, static () => { });
                }

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task<Simulation> ReplayAsync(Guid marker)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([root], marker,
                        (profile, ct) => ScenarioSimulatorFactory.CreateAsync(settings, profile, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                    return replayed;
                }

                static void AssertButtons(MSTSLocomotive locomotive, bool pressed)
                {
                    Assert.AreEqual(pressed, locomotive.BailOff);
                    Assert.AreEqual(pressed, locomotive.TrainBrakeController.QuickReleaseButtonPressed);
                    Assert.AreEqual(pressed, locomotive.TrainBrakeController.OverchargeButtonPressed);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }
    }
}