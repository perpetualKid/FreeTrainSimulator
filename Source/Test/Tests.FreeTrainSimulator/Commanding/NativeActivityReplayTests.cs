using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;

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
            await activity.Restore(MemoryPackSerializer.Deserialize<global::FreeTrainSimulator.Models.Imported.State.ActivitySaveState>(snapshot)).ConfigureAwait(false);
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

        private static Activity AttachActivityEvents(Simulation simulator) => AttachActivityEvents(simulator, string.Empty);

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
