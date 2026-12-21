using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Online.Operations;

using GetText;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.Formats.OpenRails.Models;
using Orts.ActivityRunner.Processes;
using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Timetables;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        private const double ExploreReplayStep = 0.125;

        [TestMethod]
        [DataRow("local")]
        [DataRow("missing")]
        [DataRow("invalid")]
        public async Task ImportedSnapshotUsesOnlyDestinationStockAsync(string stock)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-imported-stock-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                Simulation source = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Source")).ConfigureAwait(false);
                SimulatorSaveState snapshot = await source.Snapshot().ConfigureAwait(false);
                string sourceEngine = source.PlayerLocomotive.WagFilePath;
                Simulation local = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Destination")).ConfigureAwait(false);
                string destinationEngine = local.PlayerLocomotive.WagFilePath;
                Assert.AreNotEqual(sourceEngine, destinationEngine);
                Simulation restored = await Simulation.CreateAsync(local.UserSettings, local.RouteModel, token).ConfigureAwait(false);
                restored.SetExplore(local.PlayerPath, local.ConsistFileName, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
                restored.BeforeRestore(source.PathName, source.InitialLocation);

                if (stock == "invalid")
                {
                    int trainIndex = source.Trains.IndexOf(source.PlayerLocomotive.Train);
                    int carIndex = source.PlayerLocomotive.Train.Cars.IndexOf(source.PlayerLocomotive);
                    TrainSaveState train = snapshot.Trains[trainIndex];
                    TrainCarSaveState car = train.TrainCars[carIndex];
                    snapshot = snapshot with
                    {
                        Trains = snapshot.Trains.SetItem(trainIndex, train with
                        {
                            TrainCars = train.TrainCars.SetItem(carIndex, car with
                            {
                                WagonSaveState = car.WagonSaveState with { WagonFile = Path.Combine(directory.FullName, "OtherStock", "BridgeEngine.eng") },
                            }),
                        }),
                    };
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => restored.RestoreImportedSaveAsync(snapshot).AsTask()).ConfigureAwait(false);
                }
                else if (stock == "missing")
                {
                    File.Delete(destinationEngine);
                    FileNotFoundException error = await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => restored.RestoreImportedSaveAsync(snapshot).AsTask()).ConfigureAwait(false);
                    Assert.AreEqual(destinationEngine, error.FileName, ignoreCase: true);
                    Assert.IsTrue(File.Exists(sourceEngine));
                }
                else
                {
                    await restored.RestoreImportedSaveAsync(snapshot).ConfigureAwait(false);
                    Assert.AreEqual(destinationEngine, restored.OriginalPlayerTrain.LeadLocomotive.WagFilePath, ignoreCase: true);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("matching", true)]
        [DataRow("untagged", true)]
        [DataRow("other session", false)]
        [DataRow("other folder", false)]
        [DataRow("other route", false)]
        [DataRow("other mode", false)]
        [DataRow("other path", false)]
        [DataRow("other activity", false)]
        [DataRow("other timetable set", false)]
        public void ManualReplayCheckpointMustMatchTheDestinationDrive(string variation, bool expectedMatch)
        {
            DrivingSessionMetadata identity = new DrivingSessionMetadata { SessionId = Guid.NewGuid() };
            ProfileSelectionsModel target = new ProfileSelectionsModel
            {
                ActivityType = variation == "other activity" ? ActivityType.Activity : variation == "other timetable set" ? ActivityType.TimeTable : ActivityType.Explorer,
                FolderName = "content",
                RouteId = "route",
                PathId = "path",
                ActivityId = "activity",
                TimetableSet = "set",
                TimetableName = "weekday",
                TimetableTrain = "player",
            };
            ProfileSelectionsModel earlier = variation switch
            {
                "other folder" => target with { FolderName = "other" },
                "other route" => target with { RouteId = "other" },
                "other mode" => target with { ActivityType = ActivityType.ExploreActivity },
                "other path" => target with { PathId = "other" },
                "other activity" => target with { ActivityId = "other" },
                "other timetable set" => target with { TimetableSet = "other" },
                _ => target with { },
            };
            DrivingSessionMetadata earlierIdentity = variation switch
            {
                "untagged" => null,
                "other session" => identity with { SessionId = Guid.NewGuid() },
                _ => identity,
            };

            Assert.AreEqual(expectedMatch, GameStateRunActivity.MatchesManualReplayCheckpoint(Save(target, identity), Save(earlier, earlierIdentity)));

            static GameSaveState Save(ProfileSelectionsModel selections, DrivingSessionMetadata drivingSession) => new GameSaveState
            {
                Metadata = new GameSaveHeader { DrivingSession = drivingSession },
                Payload = new GameSavePayload { ProfileSelections = selections, Simulator = new SimulatorSaveState { ClockTime = 42 } },
            };
        }
        private const float CheckpointBrake = 0.25f;
        private const float TargetBrake = 0.45f;
        private const float ExploreBrakeTolerance = 0.001f;
        private static readonly int[] ExpectedAttachKeys = [12, 3, 2];
        private static readonly int[] ExpectedAttachTrainNumbers = [21, 22];

        [TestMethod]
        public async Task TimetableSnapshotPreservesDelaySlotsAndOwnsPendingListsAsync()
        {
            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            TTTrain source = new TTTrain();
            typeof(Train).GetProperty(nameof(Train.TrainType)).SetValue(source, TrainType.AiNotStarted);
            typeof(Train).GetProperty(nameof(Train.RearTrackTraveller)).SetValue(source, simulator.PlayerLocomotive.Train.RearTrackTraveller);
            source.DelayedStartSettings[DelayedStartType.PathRestart] = new DelayedStart(13, 7);
            source.DelayedStartSettings[DelayedStartType.StationRestart] = new DelayedStart(29, 11);
            source.NeedAttach.Add(12, [21, 22]);
            source.NeedAttach.Add(3, []);
            source.NeedAttach.Add(2, null);

            TrainSaveState state = await source.Snapshot().ConfigureAwait(false);
            source.NeedAttach[12].Clear();
            state = MemoryPackSerializer.Deserialize<TrainSaveState>(MemoryPackSerializer.Serialize(state));
            TimetableTrainSaveState timetable = state.TimetableTrainSaveState;
            ImmutableArray<TimetableStartDelaySaveState> delays = timetable.DelayedStarts;
            Assert.AreEqual(13, delays[(int)DelayedStartType.PathRestart].FixedPart);
            Assert.AreEqual(7, delays[(int)DelayedStartType.PathRestart].RandomPart);
            Assert.AreEqual(29, delays[(int)DelayedStartType.StationRestart].FixedPart);
            Assert.AreEqual(11, delays[(int)DelayedStartType.StationRestart].RandomPart);

            TTTrain restored = new TTTrain();
            await restored.Restore(state).ConfigureAwait(false);
            Assert.AreEqual(13, restored.DelayedStartSettings[DelayedStartType.PathRestart].FixedPart);
            Assert.AreEqual(7, restored.DelayedStartSettings[DelayedStartType.PathRestart].RandomPart);
            Assert.AreEqual(29, restored.DelayedStartSettings[DelayedStartType.StationRestart].FixedPart);
            Assert.AreEqual(11, restored.DelayedStartSettings[DelayedStartType.StationRestart].RandomPart);
            Assert.AreSequenceEqual(ExpectedAttachKeys, timetable.NeedAttachEntries.Select(entry => entry.Key));
            Assert.AreSequenceEqual(ExpectedAttachTrainNumbers, restored.NeedAttach[12]);
            Assert.IsEmpty(restored.NeedAttach[3]);
            Assert.IsNull(restored.NeedAttach[2]);

            restored.NeedAttach[12].Clear();
            TTTrain restoredAgain = new TTTrain();
            await restoredAgain.Restore(state).ConfigureAwait(false);
            Assert.AreSequenceEqual(ExpectedAttachTrainNumbers, restoredAgain.NeedAttach[12]);
        }

        [TestMethod]
        [DataRow("journal")]
        [DataRow("fresh-pilot")]
        [DataRow("disabled")]
        [DataRow("failed-start")]
        public async Task ExploreJournalOnlyReplayDoesNotFallBackToPartialHistoryAsync(string mode)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreJournalOnlyReplayDoesNotFallBackToPartialHistoryAsync), [mode], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-journal-only-");
            (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "0001");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName).ConfigureAwait(false);
                CommandLog log = live.Log;
                ProfileSelectionsModel selections = StartupSelections(live);
                string replayPath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.ReplayFile);
                log.SetAlerterButton(true);
                log.SetAlerterButton(false);
                Assert.HasCount(2, log.ReplayHistory);
                if (mode == "failed-start")
                {
                    await File.WriteAllTextAsync(pair.BaselinePath, "occupied", token).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<IOException>(() => log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                        Guid.NewGuid(), Guid.NewGuid(), selections, true, token)).ConfigureAwait(false);
                }

                if (mode == "fresh-pilot")
                {
                    recording = await log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                        Guid.NewGuid(), Guid.NewGuid(), selections, true, token).ConfigureAwait(false);
                    Assert.IsTrue(log.JournalOnlyReplay);
                    log.SetAlerterButton(true);
                    Guid pilotMarker = Guid.NewGuid();
                    Assert.IsTrue(log.CaptureJournalSaveMarker(pilotMarker));
                    Assert.IsEmpty(log.ReplayHistory);
                    await recording.StopAsync().ConfigureAwait(false);
                    recording = null;

                    log.SetAlerterButton(false);
                    Assert.IsEmpty(log.ReplayHistory);
                    Assert.IsFalse(await log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid()).ConfigureAwait(false));
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(replayPath, live.ClockTime));
                    Assert.IsFalse(File.Exists(replayPath));

                    Simulation pilotReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], pilotMarker,
                        (profile, ct) => InitializeRetainedRecoveryAsync(live, profile, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(pilotReplay, token).ConfigureAwait(false);
                    Assert.IsTrue(pilotReplay.PlayerLocomotive.TrainControlSystem.AlerterButtonPressed);
                    return;
                }

                if (mode != "journal")
                {
                    Assert.IsFalse(log.JournalOnlyReplay);
                    Assert.IsFalse(await log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid()).ConfigureAwait(false));
                    await log.CaptureReplaySave(replayPath, live.ClockTime).PublishAsync(token).ConfigureAwait(false);
                    Assert.IsTrue(File.Exists(replayPath));
                    await log.LoadReplayHistoryAsync(replayPath, live.ClockTime, token).ConfigureAwait(false);
                    Assert.HasCount(3, log.ReplayHistory);
                    return;
                }

                recording = await log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), Guid.NewGuid(), selections, token).ConfigureAwait(false);
                Assert.IsFalse(log.JournalOnlyReplay, "Fresh Explore still supports the legacy companion.");
                Guid takeoverMarker = Guid.NewGuid();
                Assert.IsTrue(log.CaptureJournalSaveMarker(takeoverMarker));
                await recording.StopAsync().ConfigureAwait(false);
                recording = null;
                Simulation source = live;
                live = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], takeoverMarker,
                    (profile, ct) => InitializeRetainedRecoveryAsync(source, profile, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(live, token).ConfigureAwait(false);
                log = live.Log;
                Assert.IsFalse(await log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid()).ConfigureAwait(false));
                pair = RetainedPair(directory.FullName, "branch");
                recording = await log.BranchRecoveredCommandJournalAsync(pair.JournalPath, pair.BaselinePath, Guid.NewGuid(), token).ConfigureAwait(false);
                Assert.IsTrue(log.JournalOnlyReplay);
                log.SetAlerterButton(true);
                Guid marker = Guid.NewGuid();
                Task<bool> markerDurability = log.CaptureDurableJournalSaveMarkerAsync(marker);
                Assert.IsFalse(markerDurability.IsCompleted);
                live.Update(0);
                while (!markerDurability.IsCompleted)
                {
                    await Task.Delay(1, token).ConfigureAwait(false);
                    live.Update(0);
                }
                Assert.IsTrue(await markerDurability.ConfigureAwait(false));
                Assert.IsEmpty(log.ReplayHistory);

                log.SetAlerterButton(false);
                // Begin a legacy playback: the remaining live run can never regain an origin replay.
                BeginQueuedReplay(live);
                Assert.IsTrue(log.ReplayOwnsInput);
                Assert.IsFalse(await log.CaptureDurableJournalSaveMarkerAsync(Guid.NewGuid()).ConfigureAwait(false));
                log.TakeOverReplay();
                log.SetAlerterButton(true);
                log.SetAlerterButton(false);
                Assert.IsTrue(log.JournalOnlyReplay);
                Assert.IsEmpty(log.ReplayHistory);
                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(replayPath, live.ClockTime));
                Assert.IsFalse(File.Exists(replayPath));
                await recording.StopAsync().ConfigureAwait(false);
                recording = null;

                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker, (profile, ct) => InitializeRetainedRecoveryAsync(live, profile, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                Assert.IsTrue(replay.PlayerLocomotive.TrainControlSystem.AlerterButtonPressed);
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
        public async Task ExploreTwoSavesResumeAndReplayNativeControlsAsync(bool omitCameraHistory)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreTwoSavesResumeAndReplayNativeControlsAsync), [omitCameraHistory], TestContext).ConfigureAwait(false))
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
                AlerterExternal = !omitCameraHistory,
                PauseAtStart = false,
                LogFilePath = Path.Combine(dataRoot, "Logs"),
            };
            await profile.UpdateSettingsModel(settings, token).ConfigureAwait(false);
            ProfileSelectionsModel selections = StartupSelections(setup);
            string saveAPath = ExploreSnapshotPath(dataRoot, "explore-A");
            string saveBPath = ExploreSnapshotPath(dataRoot, "explore-B");
            string replayAPath = Path.ChangeExtension(saveAPath, FileNameExtensions.ReplayFile);
            string replayBPath = Path.ChangeExtension(saveBPath, FileNameExtensions.ReplayFile);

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
            await VerifyLiveCameraInputAsync(live).ConfigureAwait(false);
            if (omitCameraHistory)
                live.Log.RecordCameraActivity();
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
            AssertExploreMarker(live.Log.ReplayHistory[^1], "explore-B", clockB);

            Assert.IsTrue(File.Exists(saveAPath));
            Assert.IsTrue(File.Exists(saveBPath));
            Assert.IsTrue(File.Exists(replayAPath));
            Assert.IsTrue(File.Exists(replayBPath));
            GameSaveState saveA = await GameSaveFile.ReadAsync(saveAPath, token).ConfigureAwait(false);
            GameSaveState saveB = await GameSaveFile.ReadAsync(saveBPath, token).ConfigureAwait(false);
            CommandLog historyA = new CommandLog(null);
            await historyA.LoadReplayHistoryAsync(replayAPath, saveA.Payload.Simulator.ClockTime, token).ConfigureAwait(false);
            Assert.AreEqual(omitCameraHistory, historyA.CameraHistoryOmitted, "Save A camera omission flag after reload");
            AssertExploreMarker(historyA.ReplayHistory[^1], "explore-A", clockA);
            Assert.Contains(entry => entry is ReplayEntry<CameraReplayRequest> camera && camera.Payload.Action == CameraReplayAction.Front, historyA.ReplayHistory);
            Assert.IsTrue(Assert.IsInstanceOfType<ReplayEntry<ManualBellRequest>>(historyA.ReplayHistory[1]).Payload.Enabled);
            Assert.IsTrue(Assert.IsInstanceOfType<ReplayEntry<WaterScoopRequest>>(historyA.ReplayHistory[2]).Payload.Lowered);

            Simulation resumed = await RestoreExploreSaveAsync(settings, saveB, token).ConfigureAwait(false);
            await resumed.Log.LoadReplayHistoryAsync(replayBPath, saveB.Payload.Simulator.ClockTime, token).ConfigureAwait(false);
            resumed.Log.NoteStandaloneExploreResume(origin);
            Assert.IsFalse(resumed.Log.JournalOnlyReplay, "An extendable legacy prefix must remain usable after Resume.");
            AssertExploreMarker(resumed.Log.ReplayHistory[^1], "explore-B", clockB);
            AssertExploreControls(resumed, clockB, false, TargetBrake, "Resume B");
            resumed.Log.SetManualBell(true);
            string continuedReplay = Path.Combine(dataRoot, "explore-resumed" + FileNameExtensions.ReplayFile);
            await resumed.Log.CaptureReplaySave(continuedReplay, clockB).PublishAsync(token).ConfigureAwait(false);
            CommandLog continuedHistory = new CommandLog(null);
            await continuedHistory.LoadReplayHistoryAsync(continuedReplay, clockB, token).ConfigureAwait(false);
            AssertExploreMarker(continuedHistory.ReplayHistory[^3], "explore-B", clockB);
            Assert.IsTrue(Assert.IsInstanceOfType<ReplayEntry<ManualBellRequest>>(continuedHistory.ReplayHistory[^2]).Payload.Enabled);

            if (!omitCameraHistory)
            {
                CommandLog lateCabHistory = new CommandLog(resumed);
                lateCabHistory.RecordCameraOperation(clockB, new CameraReplayRequest
                {
                    Action = CameraReplayAction.EnterCab, X = 0, Y = 0, Z = 0, Duration = 0,
                });
                string lateCabReplay = Path.Combine(dataRoot, "explore-late-cab" + FileNameExtensions.ReplayFile);
                await lateCabHistory.CaptureReplaySave(lateCabReplay, clockB).PublishAsync(token).ConfigureAwait(false);
                await resumed.Log.LoadReplayHistoryAsync(lateCabReplay, clockB, token).ConfigureAwait(false);
                Assert.IsFalse(resumed.Log.CameraHistoryOmitted);
                resumed.Log.NoteStandaloneExploreResume(origin);
                Assert.IsTrue(resumed.Log.JournalOnlyReplay, "Cab entry at the Resume clock cannot replace origin occupancy.");
            }

            Simulation fromOrigin = await StartExploreReplayScenarioAsync(settings, saveB.Payload.ProfileSelections, token).ConfigureAwait(false);
            Assert.IsFalse(fromOrigin.PlayerLocomotive.LocomotivePowerSupply.MasterKey.CommandSwitch);
            Assert.IsFalse(fromOrigin.PlayerLocomotive.LocomotivePowerSupply.MasterKey.On);
            await fromOrigin.Log.LoadReplayHistoryAsync(replayBPath, saveB.Payload.Simulator.ClockTime, token).ConfigureAwait(false);
            Assert.AreEqual(omitCameraHistory, fromOrigin.Log.CameraHistoryOmitted, "Save B camera omission flag after reload");
            if (omitCameraHistory)
            {
                Simulation restrictedResume = await RestoreExploreSaveAsync(settings with { AlerterExternal = true }, saveB, token).ConfigureAwait(false);
                await restrictedResume.Log.LoadReplayHistoryAsync(replayBPath, clockB, token).ConfigureAwait(false);
                restrictedResume.Log.NoteStandaloneExploreResume(origin);
                Assert.IsTrue(restrictedResume.Log.JournalOnlyReplay);
                Assert.IsEmpty(restrictedResume.Log.ReplayHistory);

                Simulation restrictedOrigin = await StartExploreReplayScenarioAsync(settings with { AlerterExternal = true }, saveB.Payload.ProfileSelections, token).ConfigureAwait(false);
                await restrictedOrigin.Log.LoadReplayHistoryAsync(replayBPath, saveB.Payload.Simulator.ClockTime, token).ConfigureAwait(false);
                Assert.ThrowsExactly<InvalidDataException>(() => restrictedOrigin.Log.PrepareManualReplay(0));
                Assert.IsEmpty(restrictedOrigin.PendingReplayEntries, "Rejected origin replay must not queue any commands.");
            }
            fromOrigin.Log.PrepareManualReplay(0);
            Assert.Contains(entry => entry is ReplayEntry<MasterKeyRequest>, fromOrigin.PendingReplayEntries);
            Assert.Contains(entry => entry is ReplayEntry<CameraReplayRequest> camera && camera.Payload.Action == CameraReplayAction.LeaveCab, fromOrigin.PendingReplayEntries);
            fromOrigin.PlayerIsInCab = true;
            fromOrigin.Log.CameraReplaySuspended = omitCameraHistory;
            int presentationRequests = 0;
            int frontRequests = 0;
            fromOrigin.CameraPresentationRequested += (_, args) =>
            {
                presentationRequests++;
                if (args.Request.Action == CameraReplayAction.Front)
                    frontRequests++;
            };
            fromOrigin.Log.BeginReplay(false, 0);
            AdvanceExploreTo(fromOrigin, clockA);
            Assert.IsFalse(fromOrigin.PlayerIsInCab, "Recorded cab occupancy must replay even with visual playback suspended.");
            AssertExploreControls(fromOrigin, clockA, true, CheckpointBrake, "Origin replay at A");
            AssertExplorePlayback(fromOrigin, clockB, "Replay from origin");
            if (omitCameraHistory)
                Assert.AreEqual(0, presentationRequests, "Suspended visual playback must not dispatch recorded camera presentation.");
            else
                Assert.AreEqual(1, frontRequests, "Complete camera playback must dispatch the recorded outside-front request once.");

            await ReplayExploreFromCheckpointAsync(settings with { AlerterExternal = false }).ConfigureAwait(false);

            ProfileUserSettingsModel restrictedSettings = settings with { Alerter = true, AlerterExternal = true };
            Simulation snapshotOnly = await RestoreExploreSaveAsync(restrictedSettings, saveB, token).ConfigureAwait(false);
            Assert.IsEmpty(snapshotOnly.Log.ReplayHistory, "Snapshot-only Resume must not require a companion.");
            AssertExploreControls(snapshotOnly, clockB, false, TargetBrake, "Snapshot-only Resume B with external alerter");
            await snapshotOnly.Log.LoadReplayHistoryAsync(replayBPath, saveB.Payload.Simulator.ClockTime, token).ConfigureAwait(false);
            AssertExploreMarker(snapshotOnly.Log.ReplayHistory[^1], "explore-B", clockB);
            AssertExploreControls(snapshotOnly, clockB, false, TargetBrake, "Resume B after loading restricted history");

            Simulation automaticBell = await StartExploreReplayScenarioAsync(settings, selections, token).ConfigureAwait(false);
            MSTSLocomotive automaticBellTarget = automaticBell.PlayerLocomotive;
            typeof(MSTSLocomotive).GetProperty(nameof(MSTSLocomotive.DoesHornTriggerBell)).SetValue(automaticBellTarget, true);
            automaticBellTarget.ManualHorn = true;
            AdvanceExploreTo(automaticBell, origin + ExploreReplayStep);
            Assert.IsTrue(automaticBellTarget.Bell);
            Assert.AreEqual(SoundState.ContinuousSound, automaticBellTarget.BellState);
            Assert.IsFalse(automaticBellTarget.ManualBell);
            Assert.DoesNotContain(entry => entry is ReplayEntry<ManualBellRequest>, automaticBell.Log.ReplayHistory);

            async Task ReplayExploreFromCheckpointAsync(ProfileUserSettingsModel replaySettings)
            {
                ReplayHistorySnapshot history = await CommandLog.ReadReplayHistoryAsync(replayBPath, saveB.Payload.Simulator.ClockTime, token).ConfigureAwait(false);
                int checkpoint = CommandLog.FindReplayCheckpoint(history, marker => File.Exists(ExploreSnapshotPath(dataRoot, marker.FileStem)));
                Assert.IsGreaterThanOrEqualTo(0, checkpoint, "Replay From Save must find A, not fall back to the origin.");
                ReplaySaveMarker marker = AssertExploreMarker(history.Entries[checkpoint], "explore-A", clockA);
                GameSaveState previous = await GameSaveFile.ReadAsync(ExploreSnapshotPath(dataRoot, marker.FileStem), token).ConfigureAwait(false);
                Assert.AreEqual(marker.ClockTime, previous.Payload.Simulator.ClockTime);
                Simulation fromSave = await RestoreExploreSaveAsync(replaySettings, previous, token).ConfigureAwait(false);
                AssertExploreControls(fromSave, clockA, true, CheckpointBrake, "Restored checkpoint A");
                CommandLog log = fromSave.Log;
                log.InstallReplayHistory(history, token);

                replaySettings.AlerterExternal = true;
                Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(checkpoint + 1));
                Assert.IsEmpty(fromSave.PendingReplayEntries, "Rejected checkpoint replay must not queue any commands.");
                replaySettings.AlerterExternal = false;
                log.PrepareManualReplay(checkpoint + 1);
                Assert.Contains(entry => entry is ReplayEntry<MasterKeyRequest>, log.ReplayHistory, "The key request belongs to the retained prefix.");
                Assert.HasCount(7, fromSave.PendingReplayEntries, "Only the requests after A and the terminal marker may be replayed.");
                ReplayEntry<OdometerDirectionRequest> direction = Assert.IsInstanceOfType<ReplayEntry<OdometerDirectionRequest>>(fromSave.PendingReplayEntries[0]);
                ReplayEntry<TrainBrakeValue> brake = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(fromSave.PendingReplayEntries[1]);
                Assert.AreEqual(suffixClock, direction.ClockTime, "Odometer command clock");
                Assert.AreEqual(suffixClock, brake.ClockTime, "Train-brake command clock");
                Assert.IsFalse(direction.Payload.CountingUp);
                Assert.AreEqual(TargetBrake, brake.Payload.Value, ExploreBrakeTolerance);
                ReplayEntry<ManualBellRequest> bell = Assert.IsInstanceOfType<ReplayEntry<ManualBellRequest>>(fromSave.PendingReplayEntries[2]);
                ReplayEntry<WaterScoopRequest> scoop = Assert.IsInstanceOfType<ReplayEntry<WaterScoopRequest>>(fromSave.PendingReplayEntries[3]);
                Assert.AreEqual(suffixClock, bell.ClockTime, "Bell command clock");
                Assert.AreEqual(suffixClock, scoop.ClockTime, "Scoop command clock");
                Assert.IsFalse(bell.Payload.Enabled);
                Assert.IsFalse(scoop.Payload.Lowered);
                Assert.IsFalse(Assert.IsInstanceOfType<ReplayEntry<SanderRequest>>(fromSave.PendingReplayEntries[4]).Payload.Enabled);
                Assert.IsFalse(Assert.IsInstanceOfType<ReplayEntry<VacuumExhausterRequest>>(fromSave.PendingReplayEntries[5]).Payload.Enabled);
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
                Metadata = new GameSaveHeader
                {
                    Route = simulator.RouteModel.Id,
                    Path = simulator.PathName,
                    InitialLocation = simulator.InitialLocation,
                    PlayerLocation = simulator.OriginalPlayerTrain.FrontLocation,
                    GameTime = simulator.GameTime,
                },
                Payload = new GameSavePayload
                {
                    ProfileSelections = selections,
                    Viewer = new ViewerSaveState
                    {
                        PlayerTrainIndex = simulator.Trains.IndexOf(simulator.OriginalPlayerTrain),
                        PlayerLocomotiveIndex = simulator.OriginalPlayerTrain.Cars.IndexOf(simulator.PlayerLocomotive),
                    },
                    Simulator = await simulator.Snapshot().ConfigureAwait(false),
                },
            };
            PendingReplaySave replay = simulator.Log.CaptureReplaySave(Path.ChangeExtension(path, FileNameExtensions.ReplayFile), state.Payload.Simulator.ClockTime);
            await GameSaveFile.PublishNewAsync(path, state, token).ConfigureAwait(false);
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
            Simulation simulator = await ScenarioSimulatorFactory.CreateAsync(settings, state.Payload.ProfileSelections, token).ConfigureAwait(false);
            simulator.BeforeRestore(state.Metadata.Path, state.Metadata.InitialLocation);
            await simulator.Restore(state.Payload.Simulator).ConfigureAwait(false);
            // Explore's driven cab is identified by Viewer.Restore, not necessarily by a saved train lead index.
            simulator.PlayerLocomotive = (MSTSLocomotive)simulator.Trains[state.Payload.Viewer.PlayerTrainIndex].Cars[state.Payload.Viewer.PlayerLocomotiveIndex];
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
            AssertExploreMarker(simulator.PendingReplayEntries[^1], "explore-B", clock);
            AdvanceExploreTo(simulator, clock);
            Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status, phase);
            Assert.IsEmpty(simulator.PendingReplayEntries, phase);
            AssertExploreMarker(simulator.Log.ReplayHistory[^1], "explore-B", clock);
            AssertExploreControls(simulator, clock, false, TargetBrake, phase);
        }

        private static void AdvanceExploreTo(Simulation simulator, double clock)
        {
            int steps = (int)((clock - simulator.ClockTime) / ExploreReplayStep);
            for (int step = 0; step < steps; step++)
                simulator.Update(ExploreReplayStep, ReplayWaitMode.Accelerated);
            Assert.AreEqual(clock, simulator.ClockTime);
        }

        private static async Task VerifyLiveCameraInputAsync(Simulation simulator)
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
            int commandCount = simulator.Log.ReplayHistory.Count;
            simulator.PlayerIsInCab = true;
            viewer.UseFrontCamera();
            Assert.AreSame(viewer.FrontCamera, viewer.Camera);
            Assert.IsFalse(simulator.PlayerIsInCab);
            Assert.HasCount(commandCount + 2, simulator.Log.ReplayHistory);

            MethodInfo applyReplay = typeof(Camera).GetMethod("ApplyCameraReplay", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo advanceReplay = typeof(Camera).GetMethod("AdvanceCameraReplay", BindingFlags.Instance | BindingFlags.NonPublic);
            foreach (TrackingCamera camera in new[] { viewer.FrontCamera, new TrackingCamera(viewer, false) })
            {
                CameraSaveState start = await camera.Snapshot().ConfigureAwait(false);
                foreach ((CameraReplayAction action, float initial, float target) in new[]
                {
                    (CameraReplayAction.TrackY, start.TrackingPosition.Y, start.TrackingPosition.Y + 0.5f),
                    (CameraReplayAction.TrackDistance, start.TrackingPosition.Z, Math.Min(99f, start.TrackingPosition.Z + 8f)),
                })
                {
                    applyReplay.Invoke(camera, [new CameraReplayRequest { Action = action, X = target, Y = 0, Z = 0, Duration = 2 }, simulator.ClockTime]);
                    advanceReplay.Invoke(camera, [simulator.ClockTime + 1]);
                    CameraSaveState middle = await camera.Snapshot().ConfigureAwait(false);
                    Assert.AreEqual((initial + target) / 2, TrackingValue(action, middle), 0.0001f);
                    advanceReplay.Invoke(camera, [simulator.ClockTime + 2]);
                    CameraSaveState end = await camera.Snapshot().ConfigureAwait(false);
                    Assert.AreEqual(target, TrackingValue(action, end), 0.0001f);
                }
            }

            MethodInfo trigger = typeof(UserCommandController<UserCommand>).GetMethod("Trigger", BindingFlags.Instance | BindingFlags.NonPublic, null,
                [typeof(UserCommand), typeof(KeyEventType), typeof(UserCommandArgs), typeof(GameTime)], null);
            PropertyInfo cameraProperty = typeof(Viewer).GetProperty(nameof(Viewer.Camera));
            foreach (InsideCamera3D camera in new InsideCamera3D[] { new CabCamera3D(viewer), new PassengerCamera(viewer) })
            {
                cameraProperty.SetValue(viewer, camera);
                float initialX = (await camera.Snapshot().ConfigureAwait(false)).TargetLocation.Location.X;
                int historyCount = simulator.Log.ReplayHistory.Count;
                TriggerKey(viewer, UserCommand.CameraRotateRight, KeyEventType.KeyPressed);
                Assert.AreEqual(initialX, (await camera.Snapshot().ConfigureAwait(false)).TargetLocation.Location.X);
                trigger.Invoke(viewer.UserCommandController, [UserCommand.CameraRotateRight, KeyEventType.KeyDown, UserCommandArgs.Empty, new GameTime(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1))]);
                float heldX = (await camera.Snapshot().ConfigureAwait(false)).TargetLocation.Location.X;
                Assert.IsGreaterThan(initialX, heldX);
                TriggerKey(viewer, UserCommand.CameraRotateRight, KeyEventType.KeyReleased);
                float releasedX = (await camera.Snapshot().ConfigureAwait(false)).TargetLocation.Location.X;
                Assert.AreEqual(camera is CabCamera3D ? heldX + (heldX - initialX) : heldX, releasedX);
                Assert.HasCount(camera is CabCamera3D ? 2 : 1, simulator.Log.ReplayHistory.Skip(historyCount).ToArray());
            }

            CabCamera cab = new CabCamera(viewer);
            cameraProperty.SetValue(viewer, cab);
            typeof(Viewer).GetProperty(nameof(Viewer.CabHeightPixels)).SetValue(viewer, 900);
            viewer.CabYOffsetPixels = -150;
            int cabHistory = simulator.Log.ReplayHistory.Count;
            SendStep(UserCommand.CameraPanUp);
            Assert.AreEqual(-100, viewer.CabYOffsetPixels);
            ReplayEntry<CameraReplayRequest> cabPan = Assert.IsInstanceOfType<ReplayEntry<CameraReplayRequest>>(simulator.Log.ReplayHistory[cabHistory]);
            Assert.AreEqual(CameraReplayAction.Cab2DPan, cabPan.Payload.Action);
            viewer.CabYOffsetPixels = -150;
            applyReplay.Invoke(cab, [cabPan.Payload, cabPan.ClockTime]);
            Assert.AreEqual(-100, viewer.CabYOffsetPixels);
            viewer.CabYOffsetPixels = 0;
            int beforeNoOp = simulator.Log.ReplayHistory.Count;
            SendStep(UserCommand.CameraPanUp);
            Assert.HasCount(beforeNoOp, simulator.Log.ReplayHistory);

            TracksideCamera trackside = new TracksideCamera(viewer);
            cameraProperty.SetValue(viewer, trackside);
            CameraSaveState tracksideOrigin = (await trackside.Snapshot().ConfigureAwait(false)) with
            {
                Location = simulator.OriginalPlayerTrain.FrontLocation,
            };
            await trackside.Restore(tracksideOrigin).ConfigureAwait(false);
            int tracksideHistory = simulator.Log.ReplayHistory.Count;
            SendStep(UserCommand.CameraPanRight);
            SendStep(UserCommand.CameraZoomIn);
            trackside.XnaView = Matrix.CreateRotationY(0.75f);
            SendStep(UserCommand.CameraPanUp);
            CameraSaveState tracksideCheckpoint = await trackside.Snapshot().ConfigureAwait(false);
            Assert.AreEqual(0.5f, tracksideCheckpoint.MovementAccumulator.X);
            Assert.AreEqual(1f, tracksideCheckpoint.MovementAccumulator.Z);
            Assert.AreEqual(0.5f, tracksideCheckpoint.TracksideAltitudeOffset);
            Assert.AreEqual(0.75f, Math.Abs(tracksideCheckpoint.TrackingRotation.Y), 0.0001f);
            SendStep(UserCommand.CameraPanDown);
            CameraSaveState tracksideEnd = await trackside.Snapshot().ConfigureAwait(false);
            Assert.AreEqual(0f, tracksideEnd.TracksideAltitudeOffset);

            ReplayEntry<CameraReplayRequest>[] tracksideInputs = simulator.Log.ReplayHistory.Skip(tracksideHistory).Cast<ReplayEntry<CameraReplayRequest>>().ToArray();
            Assert.AreSequenceEqual(new[] { CameraReplayAction.TracksidePan, CameraReplayAction.TracksideZoom, CameraReplayAction.TracksideElevation, CameraReplayAction.TracksideElevation }, tracksideInputs.Select(entry => entry.Payload.Action).ToArray());
            TracksideCamera playback = new TracksideCamera(viewer);
            CameraReplayRequest placement = new CameraReplayRequest
            {
                Action = CameraReplayAction.TracksidePlacement, X = 0, Y = 0, Z = 0, Duration = 0,
                Location = tracksideOrigin.Location, TracksideAnchor = tracksideOrigin.Location,
            };
            CameraSaveState differentStart = (await playback.Snapshot().ConfigureAwait(false)) with
            {
                Location = tracksideOrigin.Location.ChangeElevation(100),
            };
            await playback.Restore(differentStart).ConfigureAwait(false);
            applyReplay.Invoke(playback, [placement, simulator.ClockTime]);
            CameraSaveState placed = await playback.Snapshot().ConfigureAwait(false);
            Assert.AreEqual(tracksideOrigin.Location, placed.Location);
            Assert.AreEqual(placement.TracksideAnchor, placed.TracksideAnchor);
            foreach (ReplayEntry<CameraReplayRequest> entry in tracksideInputs)
                applyReplay.Invoke(playback, [entry.Payload, entry.ClockTime]);
            Assert.AreEqual(tracksideEnd.Location, (await playback.Snapshot().ConfigureAwait(false)).Location);
            await playback.Restore(tracksideCheckpoint).ConfigureAwait(false);
            applyReplay.Invoke(playback, [tracksideInputs[^1].Payload, tracksideInputs[^1].ClockTime]);
            CameraSaveState checkpointEnd = await playback.Snapshot().ConfigureAwait(false);
            Assert.AreEqual(tracksideEnd.Location, checkpointEnd.Location);
            Assert.AreEqual(0f, checkpointEnd.TracksideAltitudeOffset);

            void SendStep(UserCommand command) => trigger.Invoke(viewer.UserCommandController, [command, KeyEventType.KeyDown, UserCommandArgs.Empty, new GameTime(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(0.1))]);

            static float TrackingValue(CameraReplayAction action, CameraSaveState state) => action == CameraReplayAction.TrackY ? state.TrackingPosition.Y : state.TrackingPosition.Z;
        }

        private sealed class HeadlessFrontCamera(Viewer viewer) : TrackingCamera(viewer, true)
        {
            // Activation is real; the per-frame update requires the desktop world and OpenAL listener.
            public override void Update(in ElapsedTime elapsedTime) { }
        }
    }
}