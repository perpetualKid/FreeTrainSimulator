using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task AnalogReverserReplaysAbsolutePositionAtSameClockAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(AnalogReverserReplaysAbsolutePositionAtSameClockAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-analog-reverser-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) reverseCheckpoint = RetainedPair(directory.FullName, "0003");
            (string JournalPath, string BaselinePath) neutralCheckpoint = RetainedPair(directory.FullName, "0004");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync().ConfigureAwait(false);
                Viewer viewer = CreateDrivingViewer(live);
                live.PlayerLocomotive.SetDirection(MidpointDirection.N);
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(100));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid forward = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(forward));
                Assert.AreEqual(MidpointDirection.Forward, live.PlayerLocomotive.Direction);
                TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(-100));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, reverseCheckpoint.JournalPath, reverseCheckpoint.BaselinePath, token).ConfigureAwait(false);
                Guid reverse = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(reverse));
                Assert.AreEqual(MidpointDirection.Reverse, live.PlayerLocomotive.Direction);
                CabViewDiscreteRenderer cab = CreateCabPointerControl(viewer, CabViewControlType.Direction, CabViewControlStyle.None, out _);
                cab.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(60, 0));
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, neutralCheckpoint.JournalPath, neutralCheckpoint.BaselinePath, token).ConfigureAwait(false);
                Guid neutral = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(neutral));
                Assert.AreEqual(MidpointDirection.N, live.PlayerLocomotive.Direction);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    await AssertMarkerAsync(forward, segment, MidpointDirection.Forward, 100).ConfigureAwait(false);
                    await AssertMarkerAsync(reverse, segment, MidpointDirection.Reverse, -100).ConfigureAwait(false);
                    await AssertMarkerAsync(neutral, segment, MidpointDirection.N, -100).ConfigureAwait(false);
                }
                await AssertMarkerAsync(reverse, 3, MidpointDirection.Reverse, -100).ConfigureAwait(false);
                await AssertMarkerAsync(neutral, 4, MidpointDirection.N, -100).ConfigureAwait(false);

                async Task AssertMarkerAsync(Guid marker, int segment, MidpointDirection expected, float muReverser)
                {
                    Simulation playback = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor, reverseCheckpoint, neutralCheckpoint], marker, null, segment,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    Assert.AreEqual(expected, playback.PlayerLocomotive.Direction);
                    Assert.AreEqual(muReverser, playback.PlayerLocomotive.Train.MUReverserPercent);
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
        public async Task CabReverserBypassesKeyboardSpeedInterlockAndReplaysOnlyOnItsRecordedLeadAsync(bool flipLead)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabReverserBypassesKeyboardSpeedInterlockAndReplaysOnlyOnItsRecordedLeadAsync), [flipLead], TestContext).ConfigureAwait(false))
                return;

            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(live);
            MSTSLocomotive lead = live.PlayerLocomotive;
            lead.SetDirection(MidpointDirection.Forward);
            lead.SpeedMpS = 2;
            BeginQueuedReplay(live);

            TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
            Assert.IsTrue(live.Log.ReplayActive);
            Assert.AreEqual(MidpointDirection.Forward, lead.Direction);
            Assert.IsEmpty(live.Log.ReplayHistory);

            CabViewDiscreteRenderer reverser = CreateCabPointerControl(viewer, CabViewControlType.Direction, CabViewControlStyle.None, out _);
            reverser.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(-60, 0));
            Assert.IsFalse(live.Log.ReplayActive);
            Assert.AreEqual(MidpointDirection.N, lead.Direction);
            Assert.AreEqual(-100f, lead.Train.MUReverserPercent);
            Assert.HasCount(1, live.Log.ReplayHistory);
            Assert.IsFalse(Assert.IsInstanceOfType<ReplayEntry<ReverserRequest>>(live.Log.ReplayHistory[0]).Payload.Forward);

            double clock = live.ClockTime;
            string path = Path.Combine("TestResults", $"reverser-{Guid.NewGuid():N}{FileNameExtensions.ReplayFile}");
            try
            {
                await live.Log.CaptureReplaySave(path, clock).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);

                Simulation playback = await CreateExploreAsync().ConfigureAwait(false);
                MSTSLocomotive replayLead = playback.PlayerLocomotive;
                replayLead.SetDirection(MidpointDirection.Forward);
                await playback.Log.LoadReplayHistoryAsync(path, clock, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.ThrowsExactly<InvalidDataException>(() => playback.Log.PrepareManualReplay(1));
                playback.Log.PrepareManualReplay(0);
                playback.Log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Complete, playback.Update(0, ReplayWaitMode.Accelerated).Status);
                Assert.AreEqual(MidpointDirection.N, replayLead.Direction);
                Assert.AreEqual(-100f, replayLead.Train.MUReverserPercent);

                await playback.Log.LoadReplayHistoryAsync(path, clock, TestContext.CancellationToken).ConfigureAwait(false);
                if (flipLead)
                    typeof(TrainCar).GetProperty(nameof(TrainCar.Flipped)).SetValue(replayLead, !replayLead.Flipped);
                MidpointDirection trainDirection = replayLead.Flipped ? MidpointDirection.Reverse : MidpointDirection.Forward;
                typeof(Train).GetProperty(nameof(Train.MUDirection)).SetValue(replayLead.Train, trainDirection);
                Assert.AreEqual(MidpointDirection.Forward, replayLead.Direction);
                if (!flipLead)
                    typeof(TrainCar).GetProperty(nameof(TrainCar.CarID)).SetValue(replayLead, "not-the-recorded-lead");
                playback.Log.PrepareManualReplay(0);
                playback.Log.BeginReplay(false, 0);
                Assert.ThrowsExactly<InvalidDataException>(() => playback.Update(0, ReplayWaitMode.Accelerated));
                Assert.AreEqual(trainDirection, replayLead.Train.MUDirection);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task OnlyEffectiveAnalogDirectionChangesInvalidateManualReplayAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(OnlyEffectiveAnalogDirectionChangesInvalidateManualReplayAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(live);
            MSTSLocomotive lead = live.PlayerLocomotive;
            lead.SetDirection(MidpointDirection.N);
            string path = Path.Combine("TestResults", "analog-reverser" + FileNameExtensions.ReplayFile);

            TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(0));
            lead.ThrottlePercent = 10;
            TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(100));
            Assert.AreEqual(MidpointDirection.N, lead.Direction);
            _ = live.Log.CaptureReplaySave(path, live.ClockTime);

            lead.ThrottlePercent = 0;
            TriggerAnalog(viewer, AnalogUserCommand.Direction, Percentage(100));
            Assert.AreEqual(MidpointDirection.Forward, lead.Direction);
            Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(path, live.ClockTime));
        }

        [TestMethod]
        public async Task UnsupportedKeyboardReverserKeepsLiveFeedbackWithoutPublishingReplayAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(UnsupportedKeyboardReverserKeepsLiveFeedbackWithoutPublishingReplayAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation live = await CreateExploreAsync().ConfigureAwait(false);
            Viewer viewer = CreateDrivingViewer(live);
            MSTSLocomotive lead = live.PlayerLocomotive;
            lead.SetDirection(MidpointDirection.Forward);
            typeof(Simulation).GetProperty(nameof(Simulation.OriginalPlayerTrain)).SetValue(live, null);
            BeginQueuedReplay(live);

            // Unlike the journal-supported key, the legacy fallback takes over even at the end position.
            TriggerKey(viewer, UserCommand.ControlReverserForward, KeyEventType.KeyPressed);
            Assert.IsFalse(live.Log.ReplayActive);
            Assert.AreEqual(MidpointDirection.Forward, lead.Direction);
            TriggerKey(viewer, UserCommand.ControlReverserBackward, KeyEventType.KeyPressed);
            Assert.AreEqual(MidpointDirection.N, lead.Direction);
            Assert.IsEmpty(live.Log.ReplayHistory);
            Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave("unsupported-reverser" + FileNameExtensions.ReplayFile, live.ClockTime));
        }

        [TestMethod]
        public async Task SteamCabDirectionUsesOnlyTheContinuousCutoffRequestAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SteamCabDirectionUsesOnlyTheContinuousCutoffRequestAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation live = await CreateSteamExploreAsync(SteamEngineType.Compound, TestContext.CancellationToken).ConfigureAwait(false);
            MSTSSteamLocomotive steam = Assert.IsInstanceOfType<MSTSSteamLocomotive>(live.PlayerLocomotive);
            CreateSteamViewer(live, out Viewer viewer);
            steam.SetCutoffValue(0);
            live.Log.ReplayHistory.Clear();
            BeginQueuedReplay(live);

            CabViewDiscreteRenderer reverser = CreateCabPointerControl(viewer, CabViewControlType.Direction, CabViewControlStyle.Pressed, out _);
            reverser.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            reverser.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);

            Assert.IsFalse(live.Log.ReplayActive);
            Assert.AreEqual(1f, steam.CutoffController.UpdateValue);
            Assert.HasCount(1, live.Log.ReplayHistory);
            SteamHandleRequest request = Assert.IsInstanceOfType<ReplayEntry<SteamHandleRequest>>(live.Log.ReplayHistory[0]).Payload;
            Assert.AreEqual(SteamHandleControl.Cutoff, request.Control);
            Assert.AreEqual(SteamHandleAction.Increase, request.Action);
            Assert.IsNull(request.Value);
        }
    }
}
