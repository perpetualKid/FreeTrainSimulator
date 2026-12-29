using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Parsers;
using Orts.Simulation;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using ActivityDefinition = Orts.Formats.Msts.Models.Activity;
using ActivityEvents = Orts.Formats.Msts.Models.ActivityEvents;
using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(0.5, false, false, true)]
        [DataRow(0.5001, false, false, false)]
        [DataRow(0.25, true, false, true)]
        [DataRow(0.25, false, true, true)]
        public async Task ActivityAcknowledgementReplaysWithNativeToleranceAndWaitModesAsync(double offset, bool manual, bool cutoff, bool expectedToApply)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ActivityAcknowledgementReplaysWithNativeToleranceAndWaitModesAsync),
                [offset, manual, cutoff, expectedToApply], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.Update(1);
            double startGameTime = simulator.GameTime;
            double startClock = simulator.ClockTime;
            Activity activity = AttachActivityEvents(simulator);
            activity.Update();
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            Assert.IsTrue(simulator.GamePaused);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("pending" + FileNameExtensions.ReplayFile, simulator.ClockTime));
            Assert.IsFalse(simulator.Log.AcknowledgeActivity(activity.EventList[1], 60), "An identical label and ID do not make the second popup the first.");
            Assert.IsFalse(simulator.Log.AcknowledgeActivity(null, 60));
            Assert.IsEmpty(simulator.Log.ReplayHistory);
            Assert.IsTrue(simulator.Log.AcknowledgeActivity(activity.EventList[0], 60));
            Assert.IsFalse(simulator.Log.AcknowledgeActivity(activity.EventList[0], 60));
            Assert.IsFalse(activity.PendingEvent);
            Assert.IsFalse(simulator.GamePaused);

            ReplayEntry<ActivityAcknowledgementRequest> recorded = simulator.Log.ReplayHistory.OfType<ReplayEntry<ActivityAcknowledgementRequest>>().Single();
            Assert.AreEqual(simulator.ClockTime, recorded.ClockTime);
            Assert.AreEqual(0, recorded.Payload.EventIndex);
            Assert.AreEqual(7, recorded.Payload.EventId);
            Assert.AreEqual(1, recorded.Payload.TriggerCount);
            Assert.AreEqual(60d, recorded.Payload.PauseDurationSeconds);
            ReplayEntry<ActivityAcknowledgementRequest> decoded = MemoryPackSerializer.Deserialize<ReplayEntry<ActivityAcknowledgementRequest>>(MemoryPackSerializer.Serialize(recorded));
            Assert.AreEqual(recorded.Payload, decoded.Payload);

            activity = AttachActivityEvents(simulator);
            activity.Update();
            simulator.Log.ReplayHistory.Clear();
            simulator.PendingReplayEntries.Add(new ReplayEntry<ActivityAcknowledgementRequest>(simulator.ClockTime + offset, decoded.Payload));
            simulator.Log.BeginReplay(cutoff, 0);
            if (manual)
                simulator.Log.SuspendReplay();

            ReplayUpdateResult update = simulator.Update(5, ReplayWaitMode.RealTime);
            Assert.AreEqual(manual ? ReplayPlaybackState.Suspended : cutoff || !expectedToApply ? ReplayPlaybackState.Blocked : ReplayPlaybackState.Waiting, update.Status);
            Assert.AreEqual(0d, update.ConsumedClockSeconds);
            Assert.AreEqual(0d, update.PendingClockSeconds);
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            Assert.HasCount(1, simulator.PendingReplayEntries);

            if (manual)
            {
                simulator.Log.ResumeReplay();
                Assert.IsTrue(simulator.GamePaused);
            }
            if (cutoff)
                simulator.Log.ContinueReplay();
            update = simulator.Update(0, ReplayWaitMode.Accelerated);

            Assert.AreEqual(expectedToApply ? ReplayPlaybackState.Complete : ReplayPlaybackState.Blocked, update.Status);
            Assert.AreEqual(!expectedToApply, activity.PendingEvent);
            Assert.AreEqual(!expectedToApply, simulator.GamePaused);
            Assert.AreEqual(startGameTime, simulator.GameTime);
            Assert.AreEqual(startClock, simulator.ClockTime);
        }

        [TestMethod]
        public async Task OriginReplayAcknowledgesTwoIdenticallyNamedEventsInNativeOrderAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OriginReplayAcknowledgesTwoIdenticallyNamedEventsInNativeOrderAsync),
                [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachActivityEvents(simulator);
            double start = simulator.ClockTime;
            for (int index = 0; index < 2; index++)
            {
                simulator.PendingReplayEntries.Add(new ReplayEntry<ActivityAcknowledgementRequest>(start + index + 1, new ActivityAcknowledgementRequest
                {
                    EventIndex = index,
                    EventId = 7,
                    TriggerCount = 1,
                    PauseDurationSeconds = 60,
                }));
            }
            simulator.Log.BeginReplay(false, 0);

            ReplayUpdateResult waiting = simulator.Update(2, ReplayWaitMode.RealTime);
            Assert.AreEqual(ReplayPlaybackState.Waiting, waiting.Status);
            Assert.AreEqual(1d, waiting.ConsumedClockSeconds);
            Assert.AreEqual(1d, waiting.PendingClockSeconds);
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            Assert.AreEqual(1d, simulator.Update(5, ReplayWaitMode.RealTime).PendingClockSeconds);

            ReplayUpdateResult update = simulator.Update(0, ReplayWaitMode.Accelerated);

            Assert.AreEqual(ReplayPlaybackState.Complete, update.Status);
            Assert.AreEqual(1d, update.ConsumedClockSeconds);
            Assert.AreEqual(0d, update.PendingClockSeconds);
            Assert.AreEqual(start + 2, simulator.ClockTime);
            Assert.IsFalse(activity.PendingEvent);
            Assert.IsFalse(simulator.GamePaused);
            Assert.AreEqual(1, activity.EventList[0].TimesTriggered);
            Assert.AreEqual(1, activity.EventList[1].TimesTriggered);
            Assert.IsEmpty(simulator.PendingReplayEntries);
        }

        [TestMethod]
        [DataRow(CameraReplayAction.Front, 0d, true, true)]
        [DataRow(CameraReplayAction.Front, 0.125d, true, false)]
        [DataRow(CameraReplayAction.Front, 0d, false, false)]
        [DataRow(CameraReplayAction.EnterCab, 0d, true, false)]
        public async Task OnlyDueSuspendedPresentationCanDrainBeforeNativeAcknowledgementAsync(CameraReplayAction action, double offset, bool suspended, bool canDrain)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OnlyDueSuspendedPresentationCanDrainBeforeNativeAcknowledgementAsync),
                [action, offset, suspended, canDrain], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.Update(1);
            simulator.PlayerIsInCab = false;
            double clock = simulator.ClockTime;
            Activity activity = AttachActivityEvents(simulator);
            activity.Update();
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            simulator.Log.ReplayHistory.Clear();
            simulator.CameraPresentationRequested += (_, _) => Assert.Fail("Presentation was requested while the native activity was paused.");
            ReplayEntry<CameraReplayRequest> camera = new ReplayEntry<CameraReplayRequest>(clock + offset, new CameraReplayRequest { Action = action, X = 0, Y = 0, Z = 0, Duration = 0 });
            ReplayEntry<ActivityAcknowledgementRequest> acknowledgement = new ReplayEntry<ActivityAcknowledgementRequest>(clock + 0.25, new ActivityAcknowledgementRequest
            {
                EventIndex = 0,
                EventId = 7,
                TriggerCount = 1,
                PauseDurationSeconds = 60,
            });
            simulator.PendingReplayEntries.Add(camera);
            simulator.PendingReplayEntries.Add(acknowledgement);
            simulator.Log.BeginReplay(false, 0);
            simulator.Log.CameraReplaySuspended = suspended;

            ReplayUpdateResult waiting = simulator.Update(2, ReplayWaitMode.RealTime);

            Assert.AreEqual(canDrain ? ReplayPlaybackState.Waiting : ReplayPlaybackState.Blocked, waiting.Status);
            Assert.AreEqual(0d, waiting.ConsumedClockSeconds);
            Assert.AreEqual(0d, waiting.PendingClockSeconds);
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            Assert.HasCount(canDrain ? 1 : 2, simulator.PendingReplayEntries);
            Assert.AreSame(canDrain ? (IReplayEntry)acknowledgement : camera, simulator.PendingReplayEntries[0]);
            Assert.AreSequenceEqual(canDrain ? new IReplayEntry[] { camera } : Array.Empty<IReplayEntry>(), simulator.Log.ReplayHistory);

            ReplayUpdateResult resumed = simulator.Update(0, ReplayWaitMode.Accelerated);

            Assert.AreEqual(canDrain ? ReplayPlaybackState.Complete : ReplayPlaybackState.Blocked, resumed.Status);
            Assert.AreEqual(!canDrain, simulator.GamePaused);
            Assert.AreEqual(!canDrain, activity.PendingEvent);
            Assert.IsFalse(simulator.PlayerIsInCab);
            Assert.AreEqual(clock, simulator.ClockTime);
            Assert.AreEqual(0d, resumed.ConsumedClockSeconds);
            Assert.HasCount(canDrain ? 0 : 2, simulator.PendingReplayEntries);
            if (canDrain)
                Assert.AreSequenceEqual(new IReplayEntry[] { camera, acknowledgement }, simulator.Log.ReplayHistory);
        }

        [TestMethod]
        [DataRow(1, 7, 1)]
        [DataRow(0, 8, 1)]
        [DataRow(0, 7, 2)]
        public async Task ActivityReplayRefusesAChangedPendingOccurrenceAsync(int eventIndex, int eventId, int triggerCount)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ActivityReplayRefusesAChangedPendingOccurrenceAsync),
                [eventIndex, eventId, triggerCount], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachActivityEvents(simulator);
            activity.Update();
            simulator.PendingReplayEntries.Add(new ReplayEntry<ActivityAcknowledgementRequest>(simulator.ClockTime, new ActivityAcknowledgementRequest
            {
                EventIndex = eventIndex,
                EventId = eventId,
                TriggerCount = triggerCount,
                PauseDurationSeconds = 0,
            }));
            simulator.Log.BeginReplay(false, 0);

            Assert.AreEqual(ReplayPlaybackState.Blocked, simulator.Update(1, ReplayWaitMode.Accelerated).Status);
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            Assert.IsTrue(simulator.GamePaused);
            Assert.HasCount(1, simulator.PendingReplayEntries);
            Assert.IsEmpty(simulator.Log.ReplayHistory);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ClearingNativeActivityPausePreservesOtherPauseOwnersAsync(bool cutoff)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ClearingNativeActivityPausePreservesOtherPauseOwnersAsync),
                [cutoff], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachActivityEvents(simulator);
            activity.Update();
            EventWrapper pending = activity.EventList[0];
            simulator.PendingReplayEntries.Add(new ReplaySaveMarker(simulator.ClockTime, "cutoff"));
            simulator.Log.BeginReplay(cutoff, 0);
            if (cutoff)
                Assert.AreEqual(ReplayPlaybackState.Cutoff, simulator.Update(0, ReplayWaitMode.Accelerated).Status);
            else
                simulator.Log.SuspendReplay();

            Assert.IsFalse(activity.AcknowledgeEvent(activity.EventList[1]));
            Assert.IsTrue(activity.AcknowledgeEvent(pending));
            Assert.IsFalse(activity.PendingEvent);
            Assert.IsTrue(simulator.GamePaused);
        }

        [TestMethod]
        public async Task TakingOverAtCutoffPreservesPendingActivityPauseAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(TakingOverAtCutoffPreservesPendingActivityPauseAsync),
                [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachActivityEvents(simulator);
            activity.Update();
            simulator.PendingReplayEntries.Add(new ReplaySaveMarker(simulator.ClockTime, "cutoff"));
            simulator.Log.BeginReplay(true, 0);
            Assert.AreEqual(ReplayPlaybackState.Cutoff, simulator.Update(0).Status);

            simulator.Log.TakeOverReplay();

            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsFalse(simulator.Log.ReplayCutoff);
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            Assert.IsTrue(simulator.GamePaused);
        }

        [TestMethod]
        public async Task SilentEventsDoNotPauseAndRuntimeMessagesRemainLiveOnlyAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SilentEventsDoNotPauseAndRuntimeMessagesRemainLiveOnlyAsync),
                [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachActivityEvents(simulator);
            activity.EventList[0].ActivityEvent.ActivationLevel = 0;
            activity.EventList[1].ActivityEvent.ActivationLevel = 0;
            int notifications = 0;
            activity.OnEventTriggered += (_, _) => notifications++;
            activity.Update();
            Assert.AreEqual(1, activity.EventList[2].TimesTriggered);
            Assert.AreEqual(1, notifications);
            Assert.IsFalse(activity.PendingEvent);
            Assert.IsFalse(simulator.GamePaused);

            activity.SendActivityMessage("Same", "Runtime message");
            activity.Update();
            EventWrapper runtimeMessage = activity.EventList[3];
            Assert.IsTrue(activity.IsPendingEvent(runtimeMessage));
            Assert.IsTrue(simulator.Log.AcknowledgeActivity(runtimeMessage, 2));
            Assert.IsFalse(simulator.GamePaused);
            Assert.IsEmpty(simulator.Log.ReplayHistory);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("activity" + FileNameExtensions.ReplayFile, simulator.ClockTime));
        }

        [TestMethod]
        public async Task SilentActivityCompletionRaisesOneTerminalPopupAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SilentActivityCompletionRaisesOneTerminalPopupAsync),
                [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity activity = AttachActivityEvents(simulator, "ActivitySuccess ( )");
            activity.EventList[0].ActivityEvent.ActivationLevel = 0;
            activity.EventList[1].ActivityEvent.ActivationLevel = 0;
            activity.Update();
            Assert.IsTrue(activity.Completed);
            Assert.IsFalse(simulator.GamePaused);

            byte[] snapshot = MemoryPackSerializer.Serialize(await activity.Snapshot().ConfigureAwait(false));
            activity = AttachActivityEvents(simulator, "ActivitySuccess ( )");
            await activity.Restore(MemoryPackSerializer.Deserialize<global::FreeTrainSimulator.Models.SaveState.ActivitySaveState>(snapshot)).ConfigureAwait(false);
            activity.Update();
            Assert.IsTrue(simulator.GamePaused);
            Assert.IsInstanceOfType<EventCategorySystemWrapper>(activity.EventList[3]);
            Assert.IsTrue(simulator.Log.AcknowledgeActivity(activity.EventList[3], 0));

            activity.Update();
            Assert.IsFalse(activity.PendingEvent);
            Assert.IsFalse(simulator.GamePaused);
            Assert.HasCount(4, activity.EventList);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ActivityAcknowledgementAtStartupOrAfterResumeRemainsLiveOnlyAsync(bool resumed)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ActivityAcknowledgementAtStartupOrAfterResumeRemainsLiveOnlyAsync),
                [resumed], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            if (resumed)
            {
                simulator.Update(1);
                simulator.Log.NoteSnapshotResume();
            }
            Activity activity = AttachActivityEvents(simulator);
            activity.Update();
            if (resumed)
            {
                simulator.PendingReplayEntries.Add(new ReplayEntry<ActivityAcknowledgementRequest>(simulator.ClockTime, new ActivityAcknowledgementRequest
                {
                    EventIndex = 0,
                    EventId = 7,
                    TriggerCount = 1,
                    PauseDurationSeconds = 60,
                }));
                simulator.Log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Blocked, simulator.Update(0, ReplayWaitMode.RealTime).Status);
                Assert.IsTrue(activity.IsPendingEvent(activity.EventList[0]));
            }

            Assert.IsTrue(simulator.Log.AcknowledgeActivity(activity.EventList[0], 0));
            Assert.IsEmpty(simulator.Log.ReplayHistory);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("activity" + FileNameExtensions.ReplayFile, simulator.ClockTime));
        }

        [TestMethod]
        public async Task ActivitySnapshotRestoresPendingOccurrenceAndActivationAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ActivitySnapshotRestoresPendingOccurrenceAndActivationAsync),
                [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            Activity original = AttachActivityEvents(simulator);
            original.Update();
            Assert.IsTrue(original.IsPendingEvent(original.EventList[0]));
            original.EventList[1].ActivityEvent.ActivationLevel = 3;
            ActivitySaveState snapshot = await original.Snapshot().ConfigureAwait(false);
            snapshot = MemoryPackSerializer.Deserialize<ActivitySaveState>(MemoryPackSerializer.Serialize(snapshot));

            Activity restored = AttachActivityEvents(simulator);
            simulator.GamePaused = false;
            await restored.Restore(snapshot).ConfigureAwait(false);

            Assert.IsTrue(restored.IsPendingEvent(restored.EventList[0]));
            Assert.IsFalse(restored.IsPendingEvent(restored.EventList[1]));
            Assert.AreEqual(1, restored.EventList[0].TimesTriggered);
            Assert.AreEqual(3, restored.EventList[1].ActivityEvent.ActivationLevel);
            Assert.IsTrue(simulator.GamePaused);
            Assert.IsTrue(restored.AcknowledgeEvent(restored.EventList[0]));
            Assert.IsFalse(restored.AcknowledgeEvent(restored.EventList[0]));
            Assert.IsFalse(simulator.GamePaused);
        }

        private static Activity AttachActivityEvents(Simulation simulator) => AttachActivityEvents(simulator, string.Empty);

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task AuthoredActivityNativeSnapshotRestoresPendingCompletionAsync(bool journal, bool traffic)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AuthoredActivityNativeSnapshotRestoresPendingCompletionAsync),
                [journal, traffic], TestContext).ConfigureAwait(false))
                return;

            await AssertAuthoredActivitySnapshotAsync(journal, traffic, null).ConfigureAwait(false);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        [CICondition(ConditionMode.Exclude, IgnoreMessage = "The fresh-process verifier smoke test runs only in local development.")]
        public async Task SimulatorVerifierReportsActivityTrafficBestEffortAsync(bool traffic)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SimulatorVerifierReportsActivityTrafficBestEffortAsync),
                [traffic], TestContext).ConfigureAwait(false))
                return;

            await AssertAuthoredActivitySnapshotAsync(true, traffic, ResolveVerifierExecutable()).ConfigureAwait(false);
        }

        private async Task AssertAuthoredActivitySnapshotAsync(bool journal, bool traffic, string verifierExecutable)
        {
            Assert.IsTrue(NativeTestIsolation.IsWorkerProcess);
            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            Directory.CreateDirectory(RuntimeInfo.UserDataFolder);
            CancellationToken token = TestContext.CancellationToken;
            string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
            SyntheticPathFixture fixture = new SyntheticPathFixture(TestContext, Path.Combine(dataRoot, "NativeContent"));
            Simulation setup = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            string consistId = Path.GetFileNameWithoutExtension(fixture.ConsistFile);
            const string activityId = "RecoveryPopup";
            const string aiService = "RecoveryTraffic";
            string activityPath = setup.RouteFolder.ActivityFile(activityId);
            string servicePath = setup.RouteFolder.ServiceFile(activityId);
            Directory.CreateDirectory(Path.GetDirectoryName(activityPath));
            Directory.CreateDirectory(Path.GetDirectoryName(servicePath));
            await File.WriteAllTextAsync(servicePath, $"""
                SIMISA@@@@@@@@@@JINX0v0t______

                Service_Definition ( Serial ( 1 ) Name ( {activityId} ) Train_Config ( {consistId} )
                    PathID ( "{path.Id}" ) Efficiency ( 0.9 ) TimeTable ( ) )
                """, token).ConfigureAwait(false);
            if (traffic)
            {
                string trafficPath = setup.RouteFolder.TrafficFile(aiService);
                Directory.CreateDirectory(Path.GetDirectoryName(trafficPath));
                await File.WriteAllTextAsync(setup.RouteFolder.ServiceFile(aiService), $"""
                    SIMISA@@@@@@@@@@JINX0v0t______

                    Service_Definition ( Serial ( 1 ) Name ( {aiService} ) Train_Config ( {consistId} )
                        PathID ( "{path.Id}" ) Efficiency ( 0.9 ) TimeTable ( ) )
                    """, token).ConfigureAwait(false);
                await File.WriteAllTextAsync(trafficPath, $"""
                    SIMISA@@@@@@@@@@JINX0f0t______

                    Traffic_Definition ( {aiService} Serial ( 1 ) Service_Definition ( {aiService} 39630 ) )
                    """, token).ConfigureAwait(false);
            }
            string trafficDefinition = traffic ? $"Traffic_Definition ( {aiService} Service_Definition ( {aiService} 39630 UiD ( 1 ) ) )" : string.Empty;
            await File.WriteAllTextAsync(activityPath, $"""
                SIMISA@@@@@@@@@@JINX0a0t______

                Tr_Activity (
                    Serial ( 1 )
                    Tr_Activity_Header ( RouteID ( "{setup.RouteModel.Id}" ) Name ( "Recovery popup" )
                        PathID ( "{path.Id}" ) StartTime ( 11 0 0 ) )
                    Tr_Activity_File (
                        Player_Service_Definition ( {activityId} Player_Traffic_Definition ( 39600 ) UiD ( 0 ) )
                        {trafficDefinition}
                        Events (
                            EventCategoryTime ( ID ( 7 ) Name ( Finish ) Activation_Level ( 1 ) Time ( 1 )
                                Outcomes ( DisplayMessage ( Complete ) ActivitySuccess ( ) ) )
                            EventCategoryTime ( ID ( 8 ) Name ( Later ) Activation_Level ( 3 ) Time ( 10 )
                                Outcomes ( DisplayMessage ( Later ) ) )
                        )
                    )
                )
                """, token).ConfigureAwait(false);

            ContentModel content = await ((ContentModel)null).Setup([(setup.RouteModel.Parent.Name, setup.RouteModel.Parent.ContentPath)], token).ConfigureAwait(false);
            Assert.IsNotNull(content);
            ImmutableArray<ActivityModelHeader> importedActivities = await ActivityModelImportHandler.ExpandActivityModels(setup.RouteModel, token).ConfigureAwait(false);
            ImmutableArray<ActivityModelHeader> browsedActivities = await setup.RouteModel.GetActivities(token).ConfigureAwait(false);
            foreach (ImmutableArray<ActivityModelHeader> activities in new[] { importedActivities, browsedActivities })
            {
                Assert.AreEqual(1, activities.Count(activity => activity.Id == activityId));
                Assert.AreEqual(1, activities.Count(activity => activity.ActivityType == ActivityType.Explorer));
                Assert.AreEqual(1, activities.Count(activity => activity.ActivityType == ActivityType.ExploreActivity));
            }
            ProfileSelectionsModel selections = new ProfileSelectionsModel
            {
                ActivityType = ActivityType.Activity,
                FolderName = setup.RouteModel.Parent.Name,
                RouteId = setup.RouteModel.Id,
                ActivityId = activityId,
                GamePlayAction = GamePlayAction.SingleplayerNewGame,
            };
            ProfileUserSettingsModel settings = setup.UserSettings with { Name = "AuthoredActivityReplay", PauseAtStart = false };
            Simulation live = await ScenarioSimulatorFactory.CreateAsync(settings, selections, token).ConfigureAwait(false);
            live.Start(token);
            if (journal)
            {
                Guid sessionId = Guid.NewGuid();
                string recoveryRoot = Path.Combine(dataRoot, "Sessions");
                string journalPath = CreateSessionJournalPath(sessionId);
                string baselinePath = Path.ChangeExtension(journalPath, ".baseline");
                string popupSavePath = Path.Combine(dataRoot, "authored-popup" + FileNameExtensions.SaveFile);
                string generatedSavePath = Path.Combine(dataRoot, "generated-popup" + FileNameExtensions.SaveFile);
                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath,
                    sessionId, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                MidpointDirection initialDirection = live.PlayerLocomotive.Direction;
                Task<bool> popupLink;
                float brakeAtPopupSave;
                HeadLightState headlightAtPopupSave;
                DoorState doorAtPopupSave;
                try
                {
                    live.Log.SetWiperState(true);
                    live.Log.ChangeHeadlight(HeadlightAction.Increase);
                    live.Log.ToggleCabLight();
                    live.Log.SetManualBell(true);
                    live.Log.SetSander(true);
                    live.Log.ToggleTrainDoors(DoorSide.Left);
                    live.Log.SetKeyboardPlayerPower(PlayerPowerAction.ToggleDieselEngine, static () => { });
                    live.Log.SetCabButton(CabButton.Horn, true, CabButtonSource.DrivingCommand, static () => { });
                    live.Log.SetAlerterButton(true);
                    live.PlayerLocomotive.HandleReverserKey(initialDirection != MidpointDirection.Forward, () => { });
                    Assert.AreNotEqual(initialDirection, live.PlayerLocomotive.Direction);
                    live.Update(1);
                    live.Update(0);
                    brakeAtPopupSave = live.PlayerLocomotive.TrainBrakeController.CurrentValue;
                    headlightAtPopupSave = live.PlayerLocomotive.Headlight;
                    doorAtPopupSave = live.PlayerLocomotive.Doors[DoorSide.Left].State;
                    Assert.AreNotEqual(HeadLightState.HeadlightOff, headlightAtPopupSave);
                    Assert.AreNotEqual(DoorState.Closed, doorAtPopupSave);
                    Assert.AreNotEqual(DieselEngineState.Running, ((MSTSDieselLocomotive)live.PlayerLocomotive).DieselEngines.State);
                    popupLink = await PublishSaveAsync(live, popupSavePath, sessionId).ConfigureAwait(false);
                    live.Log.SetCabButton(CabButton.Horn, false, CabButtonSource.DrivingCommand, static () => { });
                    live.Log.SetAlerterButton(false);
                    live.PlayerLocomotive.SetTrainBrakeValue(0.7f);
                    Assert.IsTrue(live.Log.AcknowledgeActivity(live.ActivityRun.EventList[0], 0));
                    live.Update(1);
                    Assert.IsTrue(live.ActivityRun.IsPendingEvent(live.ActivityRun.EventList[2]));
                    Assert.IsFalse(await (await PublishSaveAsync(live, generatedSavePath, sessionId).ConfigureAwait(false)).ConfigureAwait(false));
                    Assert.IsTrue(File.Exists(generatedSavePath));
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }
                Assert.IsTrue(await popupLink.ConfigureAwait(false));
                ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)> checkpoints =
                    await SaveTimelineCatalog.DiscoverLocalReplayCheckpointsAsync([popupSavePath, generatedSavePath], recoveryRoot,
                    ActivityType.Activity, token).ConfigureAwait(false);
                Assert.IsTrue(checkpoints.TryGetValue(popupSavePath, out (Guid SessionId, Guid CheckpointId, string ProfileName) checkpoint));
                Assert.AreEqual(settings.Name, checkpoint.ProfileName);
                Assert.IsFalse(checkpoints.ContainsKey(generatedSavePath));

                if (verifierExecutable != null)
                {
                    await PersistVerifierProfileAsync(live, dataRoot, token).ConfigureAwait(false);
                    VerifierProcessResult result = await RunVerifierProcessAsync(verifierExecutable, dataRoot,
                        ["inspect-marker", popupSavePath, "--profile", settings.Name, "--data-root", dataRoot, "--json"], token).ConfigureAwait(false);
                    Assert.AreEqual(0, result.ExitCode, $"{result.StandardOutput}{Environment.NewLine}{result.StandardError}");
                    Assert.AreEqual(string.Empty, result.StandardError);
                    using (JsonDocument report = JsonDocument.Parse(result.StandardOutput))
                    {
                        JsonElement root = report.RootElement;
                        Assert.AreEqual("fts-verify/marker-v1", root.GetProperty("schema").GetString());
                        Assert.AreEqual("inspected", root.GetProperty("outcome").GetString());
                        Assert.AreEqual(checkpoint.CheckpointId, root.GetProperty("actual").GetProperty("checkpointId").GetGuid());
                        Assert.AreEqual(traffic, root.TryGetProperty("activityTrafficBestEffort", out JsonElement bestEffort));
                        if (traffic)
                            Assert.IsTrue(bestEffort.GetBoolean());
                    }
                    return;
                }

                Simulation wrongConsist = await CommandLog.ReplayBoundJournalMarkerAsync(popupSavePath, recoveryRoot, settings.Name, InitializeAsync, token).ConfigureAwait(false);
                typeof(TrainCar).GetProperty(nameof(TrainCar.CarID)).SetValue(wrongConsist.PlayerLocomotive, "different-car");
                InvalidDataException mismatch = await Assert.ThrowsExactlyAsync<InvalidDataException>(async () =>
                    await CommandJournalRecovery.AdvanceToMarkerAsync(wrongConsist, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.Contains("does not match the recorded consist", mismatch.Message);
                Assert.AreEqual(DoorState.Closed, wrongConsist.PlayerLocomotive.Doors[DoorSide.Left].State);

                Simulation exact = await CommandLog.ReplayBoundJournalMarkerAsync(popupSavePath, recoveryRoot, settings.Name, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(exact, token).ConfigureAwait(false);
                Assert.AreEqual(39601d, exact.ClockTime);
                Assert.AreEqual(brakeAtPopupSave, exact.PlayerLocomotive.TrainBrakeController.CurrentValue);
                Assert.AreEqual(live.PlayerLocomotive.Direction, exact.PlayerLocomotive.Direction);
                Assert.IsTrue(exact.PlayerLocomotive.Wiper);
                Assert.AreEqual(headlightAtPopupSave, exact.PlayerLocomotive.Headlight);
                Assert.IsTrue(exact.PlayerLocomotive.CabLightOn);
                Assert.IsTrue(exact.PlayerLocomotive.ManualBell);
                Assert.IsTrue(exact.PlayerLocomotive.Sander);
                Assert.AreEqual(((MSTSDieselLocomotive)live.PlayerLocomotive).DieselEngines.State,
                    ((MSTSDieselLocomotive)exact.PlayerLocomotive).DieselEngines.State);
                Assert.AreEqual(doorAtPopupSave, exact.PlayerLocomotive.Doors[DoorSide.Left].State);
                Assert.AreEqual(DoorState.Closed, exact.PlayerLocomotive.Doors[DoorSide.Right].State);
                Assert.IsTrue(exact.PlayerLocomotive.ManualHorn);
                Assert.IsTrue(exact.PlayerLocomotive.TrainControlSystem.AlerterButtonPressed);
                Assert.IsTrue(exact.ActivityRun.IsPendingEvent(exact.ActivityRun.EventList[0]));
                Assert.IsTrue(exact.GamePaused);
                Assert.IsFalse(exact.Log.CanBranchRecoveredCommandJournal);
                exact.Log.TakeOverReplay();
                Assert.IsFalse(exact.PlayerLocomotive.ManualHorn);
                Assert.IsFalse(exact.PlayerLocomotive.TrainControlSystem.AlerterButtonPressed);
                Assert.IsTrue(exact.Log.JournalOnlyReplay);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayFromPreviousBoundJournalMarkerAsync(popupSavePath,
                    dataRoot, recoveryRoot, settings.Name, InitializeAsync, token)).ConfigureAwait(false);

                using (FileStream baseline = File.OpenRead(baselinePath))
                {
                    Assert.AreEqual(traffic, RecoveryBaselineHeaderCodec.ReadReplayOnly(baseline));
                    Assert.AreEqual(0L, baseline.Position);
                    RecoverySummary recoverySummary = await RecoveryBaselineHeaderCodec.ReadSummaryAsync(baseline, baseline.Length, sessionId, token).ConfigureAwait(false);
                    Assert.AreEqual(ActivityType.Activity, recoverySummary.Mode);
                    Assert.AreEqual(new TimeOnly(11, 0), recoverySummary.StartTime);
                    Assert.AreEqual(live.ActivityModel.Name, recoverySummary.PathName);
                }

                if (traffic)
                {
                    Assert.HasCount(1, live.AI.StartList);
                    Assert.HasCount(1, exact.AI.StartList);
                    Simulation inspected = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], checkpoint.CheckpointId, sessionId, InitializeAsync, token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(inspected, token).ConfigureAwait(false);
                    Assert.AreEqual(exact.ClockTime, inspected.ClockTime);
                    RecoveryCandidate candidate = RecoveryCatalog.DiscoverTimelineCandidates(recoveryRoot)
                        .Single(item => item.FolderPath == Path.GetDirectoryName(journalPath));
                    Assert.IsFalse(candidate.RecoverAvailable);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], 0,
                        (_, _) => throw new AssertFailedException("A replay-only run must be rejected before constructing a simulator."), token)).ConfigureAwait(false);
                    File.Move(journalPath, journalPath + ".unavailable");
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayBoundJournalMarkerAsync(popupSavePath, recoveryRoot, settings.Name, InitializeAsync, token)).ConfigureAwait(false);
                    GameSaveState standalone = await GameSaveModelHandler.ReadAsync(popupSavePath, token).ConfigureAwait(false);
                    Simulation resumed = await InitializeAsync(selections, token).ConfigureAwait(false);
                    resumed.BeforeRestore(live.PathName, live.InitialLocation);
                    await resumed.Restore(standalone.Simulator).ConfigureAwait(false);
                    Assert.AreEqual(39601d, resumed.ClockTime);
                    Assert.IsTrue(resumed.ActivityRun.Completed);
                    Assert.HasCount(1, resumed.AI.StartList);
                    return;
                }

                (Simulation atPopup, _) = await CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], 1,
                    (profile, ct) => ScenarioSimulatorFactory.CreateAsync(settings, profile, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(atPopup, token).ConfigureAwait(false);
                Assert.AreEqual(39601d, atPopup.ClockTime);
                Assert.AreEqual(brakeAtPopupSave, atPopup.PlayerLocomotive.TrainBrakeController.CurrentValue);
                Assert.AreEqual(live.PlayerLocomotive.Direction, atPopup.PlayerLocomotive.Direction);
                Assert.HasCount(2, atPopup.ActivityRun.EventList);
                Assert.IsTrue(atPopup.ActivityRun.IsPendingEvent(atPopup.ActivityRun.EventList[0]));
                Assert.IsTrue(atPopup.Log.CanBranchRecoveredCommandJournal);
                Guid branchSessionId = Guid.NewGuid();
                string branchJournal = CreateSessionJournalPath(branchSessionId);
                string branchSave = Path.Combine(dataRoot, "branch-popup" + FileNameExtensions.SaveFile);
                CommandJournalRecording branch = await atPopup.Log.BranchRecoveredCommandJournalAsync(branchJournal,
                    Path.ChangeExtension(branchJournal, ".baseline"), branchSessionId, token).ConfigureAwait(false);
                Task<bool> branchLink;
                try
                {
                    Assert.IsTrue(atPopup.GamePaused);
                    Assert.IsFalse(atPopup.Log.ReplayCutoff);
                    Assert.IsFalse(atPopup.Log.CanBranchRecoveredCommandJournal);
                    branchLink = await PublishSaveAsync(atPopup, branchSave, branchSessionId).ConfigureAwait(false);
                    Assert.IsTrue(atPopup.Log.AcknowledgeActivity(atPopup.ActivityRun.EventList[0], 0));
                    atPopup.Update(1);
                    Assert.IsTrue(atPopup.ActivityRun.IsPendingEvent(atPopup.ActivityRun.EventList[2]));
                    Assert.IsTrue((await branch.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                }
                finally
                {
                    await branch.StopAsync().ConfigureAwait(false);
                }
                Assert.IsTrue(await branchLink.ConfigureAwait(false));
                Simulation branchReplay = await CommandLog.ReplayBoundJournalMarkerAsync(branchSave, recoveryRoot, settings.Name, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(branchReplay, token).ConfigureAwait(false);
                Assert.AreEqual(39601d, branchReplay.ClockTime);
                Assert.AreEqual(1d, branchReplay.GameTime);
                Assert.IsTrue(branchReplay.ActivityRun.Completed);
                Assert.IsTrue(branchReplay.ActivityRun.Succeeded);
                Assert.IsTrue(branchReplay.GamePaused);
                Assert.IsTrue(branchReplay.ActivityRun.IsPendingEvent(branchReplay.ActivityRun.EventList[0]));
                branchReplay.Log.TakeOverReplay();

                (Simulation afterAcknowledgement, _) = await CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], 0,
                    (profile, ct) => ScenarioSimulatorFactory.CreateAsync(settings, profile, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(afterAcknowledgement, token).ConfigureAwait(false);
                Assert.AreEqual(39602d, afterAcknowledgement.ClockTime);
                Assert.AreEqual(live.PlayerLocomotive.TrainBrakeController.CurrentValue, afterAcknowledgement.PlayerLocomotive.TrainBrakeController.CurrentValue);
                Assert.HasCount(3, afterAcknowledgement.ActivityRun.EventList);
                Assert.IsTrue(afterAcknowledgement.ActivityRun.IsPendingEvent(afterAcknowledgement.ActivityRun.EventList[2]));
                Assert.IsFalse(afterAcknowledgement.Log.CanBranchRecoveredCommandJournal);
                Guid rejectedSessionId = Guid.NewGuid();
                string rejectedJournal = CreateSessionJournalPath(rejectedSessionId);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => afterAcknowledgement.Log.BranchRecoveredCommandJournalAsync(rejectedJournal,
                    Path.ChangeExtension(rejectedJournal, ".baseline"), rejectedSessionId, token)).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(rejectedJournal));
                Assert.IsTrue(afterAcknowledgement.Log.ReplayCutoff);
                afterAcknowledgement.Log.TakeOverReplay();

                ProfileUserSettingsModel randomized = settings with { WeatherRandomizationLevel = 1 };
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], 0,
                    (profile, ct) => ScenarioSimulatorFactory.CreateAsync(randomized, profile, ct), token)).ConfigureAwait(false);

                string changed = (await File.ReadAllTextAsync(activityPath, token).ConfigureAwait(false)).Replace("ID ( 7 )", "ID ( 9 )", StringComparison.Ordinal);
                await File.WriteAllTextAsync(activityPath, changed, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.RecoverCommandJournalAsync([(journalPath, baselinePath)], 0,
                    (profile, ct) => ScenarioSimulatorFactory.CreateAsync(settings, profile, ct), token)).ConfigureAwait(false);
                return;

                Task<Simulation> InitializeAsync(ProfileSelectionsModel profile, CancellationToken ct) => ScenarioSimulatorFactory.CreateAsync(settings, profile, ct);

                string CreateSessionJournalPath(Guid id) => Path.Combine(Directory.CreateDirectory(Path.Combine(recoveryRoot, id.ToString("N"))).FullName, "0001.journal");

                async Task<Task<bool>> PublishSaveAsync(Simulation simulator, string path, Guid id)
                {
                    Guid marker = Guid.NewGuid();
                    GameSaveState snapshot = new GameSaveState
                    {
                        GameTime = simulator.GameTime,
                        ProfileSelections = selections,
                        Viewer = new ViewerSaveState(),
                        Simulator = await simulator.Snapshot().ConfigureAwait(false),
                    };
                    return await GameSaveModelHandler.PublishNewWithTimelineAsync(path, snapshot, id, marker,
                        simulator.Log.CaptureDurableJournalSaveMarkerAsync(marker), token).ConfigureAwait(false);
                }
            }
            live.Update(1);
            Assert.AreEqual(activityId, live.ActivityModel.Id);
            Assert.IsTrue(live.ActivityRun.IsPendingEvent(live.ActivityRun.EventList[0]));
            Assert.IsTrue(live.ActivityRun.Completed);
            Assert.IsTrue(live.ActivityRun.Succeeded);
            SimulatorSaveState snapshot = await live.Snapshot().ConfigureAwait(false);
            snapshot = MemoryPackSerializer.Deserialize<SimulatorSaveState>(MemoryPackSerializer.Serialize(snapshot));

            Simulation restored = await ScenarioSimulatorFactory.CreateAsync(settings, selections, token).ConfigureAwait(false);
            restored.BeforeRestore(live.PathName, live.InitialLocation);
            await restored.Restore(snapshot).ConfigureAwait(false);
            restored.PlayerLocomotive = restored.OriginalPlayerTrain.LeadLocomotive;
            Activity activity = restored.ActivityRun;
            EventWrapper pending = activity.EventList[0];
            Assert.IsTrue(activity.IsPendingEvent(pending));
            Assert.AreEqual(7, pending.ActivityEvent.ID);
            Assert.AreEqual(1, pending.TimesTriggered);
            Assert.AreEqual(3, activity.EventList[1].ActivityEvent.ActivationLevel);
            Assert.IsTrue(restored.GamePaused);
            Assert.IsTrue(activity.Completed);
            Assert.IsTrue(activity.Succeeded);

            restored.Update(0);
            Assert.HasCount(2, activity.EventList);
            Assert.IsTrue(activity.IsPendingEvent(pending));
            Assert.IsTrue(restored.GamePaused);

            Assert.IsTrue(activity.AcknowledgeEvent(pending));
            restored.Update(0);
            Assert.HasCount(3, activity.EventList);
            EventWrapper summary = activity.EventList[2];
            Assert.IsTrue(activity.IsPendingEvent(summary));
            Assert.IsTrue(activity.AcknowledgeEvent(summary));
            restored.Update(0);
            Assert.HasCount(3, activity.EventList);
            Assert.IsFalse(activity.PendingEvent);
        }

        private static Activity AttachActivityEvents(Simulation simulator, string silentOutcomes)
        {
            string events = $"""
                (
                    EventCategoryTime ( ID ( 7 ) Name ( Same ) Activation_Level ( 1 ) Time ( 0 ) Outcomes ( DisplayMessage ( First ) ) )
                    EventCategoryTime ( ID ( 7 ) Name ( Same ) Activation_Level ( 1 ) Time ( 0 ) Outcomes ( DisplayMessage ( Second ) ) )
                    EventCategoryTime ( ID ( 9 ) Name ( Silent ) Activation_Level ( 1 ) Time ( 0 ) Outcomes ( {silentOutcomes} ) )
                )
                """;
            ActivityFile activityFile = new ActivityFile(43200, "Native replay");
            using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(events)))
            using (STFReader reader = new STFReader(stream, "events.act", Encoding.UTF8, false))
            {
                object parsedEvents = Activator.CreateInstance(typeof(ActivityEvents), BindingFlags.Instance | BindingFlags.NonPublic, null, [reader], null);
                typeof(ActivityDefinition).GetProperty(nameof(ActivityDefinition.Events)).SetValue(activityFile.Activity, parsedEvents);
            }
            Activity activity = new Activity(activityFile, new ActivityModel { StartTime = new TimeOnly(12, 0) }, simulator);
            typeof(Simulation).GetProperty(nameof(Simulation.ActivityRun)).SetValue(simulator, activity);
            Assert.HasCount(3, activity.EventList);
            return activity;
        }
    }
}
