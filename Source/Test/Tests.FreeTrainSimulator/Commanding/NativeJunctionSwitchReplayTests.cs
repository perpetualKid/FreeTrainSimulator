using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Content;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Track;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(Direction.Forward, false)]
        [DataRow(Direction.Forward, true)]
        [DataRow(Direction.Backward, false)]
        public async Task JunctionSwitchesReplayExactRoutesAndRejectChangedAuthorityAsync(Direction direction, bool signalReserved)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(JunctionSwitchesReplayExactRoutesAndRejectChangedAuthorityAsync), [direction, signalReserved], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-junction-replay-");
            CommandJournalRecording recording = null;
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "switches" + FileNameExtensions.ReplayFile);
                Simulation live = await StartJunctionExploreAsync(directory.FullName, direction, token).ConfigureAwait(false);
                TrackCircuitSection split = live.SignalEnvironment.GetJunctionSection(3);
                TrackCircuitSection rejoin = live.SignalEnvironment.GetJunctionSection(6);
                int splitRoute = split.JunctionLastRoute;
                int rejoinRoute = rejoin.JunctionLastRoute;
                (string JournalPath, string BaselinePath) pair = RetainedPair(directory.FullName, "switches");
                Guid relativeMarker = Guid.NewGuid();
                Guid finalMarker = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(pair.JournalPath, pair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                _ = live.Log.CaptureReplaySave(Path.Combine(directory.FullName, "earlier" + FileNameExtensions.ReplayFile), live.ClockTime);
                live.Update(0.05);
                int takeoverCount = 0;
                Viewer viewer = CreateTrainRequestViewer(live);
                TriggerKey(viewer, direction == Direction.Forward ? UserCommand.GameSwitchAhead : UserCommand.GameSwitchBehind, KeyEventType.KeyPressed);
                Assert.Contains(entry => entry is ReplayEntry<JunctionSwitchRequest> junction && junction.Payload.JunctionNodeIndex == 3,
                    live.Log.ReplayHistory, $"Forward switch: route={split.JunctionLastRoute}, manual={split.JunctionSetManual}, mode={live.OriginalPlayerTrain.ControlMode}.");
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(relativeMarker));
                if (direction == Direction.Forward)
                {
                    live.Log.ToggleSelectedJunction(6, CountTakeover);
                    Assert.AreEqual(1, takeoverCount);
                    Assert.AreEqual(1 - rejoinRoute, rejoin.JunctionLastRoute);
                }
                Assert.AreEqual(1 - splitRoute, split.JunctionLastRoute);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(finalMarker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                double clockTime = live.ClockTime;
                await live.Log.CaptureReplaySave(path, clockTime).PublishAsync(token).ConfigureAwait(false);
                Simulation replay = await StartJunctionExploreAsync(directory.FullName, direction, token).ConfigureAwait(false);
                split = replay.SignalEnvironment.GetJunctionSection(3);
                rejoin = replay.SignalEnvironment.GetJunctionSection(6);
                await replay.Log.LoadReplayHistoryAsync(path, clockTime, token).ConfigureAwait(false);
                replay.Update(0.05);
                JunctionSwitchRequest[] requests = replay.Log.ReplayHistory.OfType<ReplayEntry<JunctionSwitchRequest>>().Select(entry => entry.Payload).ToArray();
                Assert.AreSequenceEqual(direction == Direction.Forward ? new int?[] { 3, 6 } : [3], requests.Select(request => request.JunctionNodeIndex).ToArray());
                Assert.AreSequenceEqual(direction == Direction.Forward ? new Direction?[] { direction, null } : [direction], requests.Select(request => request.RelativeDirection).ToArray());
                Assert.AreEqual(-1, replay.Log.FindReplayCheckpoint(_ => true));
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Log.PrepareManualReplay(1));
                replay.Log.PrepareManualReplay(0);
                if (signalReserved)
                    typeof(TrackCircuitState).GetProperty(nameof(TrackCircuitState.SignalReserved)).SetValue(rejoin.CircuitState, 0);

                replay.Log.BeginReplay(false, 0);
                if (signalReserved)
                {
                    Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(0, ReplayWaitMode.Accelerated));
                    Assert.AreEqual(rejoinRoute, rejoin.JunctionLastRoute);
                }
                else
                {
                    Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0, ReplayWaitMode.Accelerated).Status);
                    if (direction == Direction.Forward)
                        Assert.AreEqual(1 - rejoinRoute, rejoin.JunctionLastRoute);
                }
                Assert.AreEqual(1 - splitRoute, split.JunctionLastRoute);

                await live.Log.LoadReplayHistoryAsync(path, clockTime, token).ConfigureAwait(false);
                live.Log.NoteSnapshotResume();
                Assert.ThrowsExactly<NotSupportedException>(() => live.Log.CaptureReplaySave(path, clockTime));

                await AssertJournalRoutesAsync(relativeMarker, rejoinRoute).ConfigureAwait(false);
                await AssertJournalRoutesAsync(finalMarker, direction == Direction.Forward ? 1 - rejoinRoute : rejoinRoute).ConfigureAwait(false);

                if (signalReserved)
                {
                    Simulation blockedReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], finalMarker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    TrackCircuitSection blocked = blockedReplay.SignalEnvironment.GetJunctionSection(6);
                    typeof(TrackCircuitState).GetProperty(nameof(TrackCircuitState.SignalReserved)).SetValue(blocked.CircuitState, 0);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await CommandJournalRecovery.AdvanceToMarkerAsync(blockedReplay, token).ConfigureAwait(false)).ConfigureAwait(false);
                    Assert.AreEqual(rejoinRoute, blocked.JunctionLastRoute);
                }

                async Task AssertJournalRoutesAsync(Guid marker, int expectedRejoin)
                {
                    Simulation journalReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([pair], marker,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(journalReplay, token).ConfigureAwait(false);
                    Assert.AreEqual(clockTime, journalReplay.ClockTime);
                    Assert.AreEqual(1 - splitRoute, journalReplay.SignalEnvironment.GetJunctionSection(3).JunctionLastRoute);
                    Assert.AreEqual(expectedRejoin, journalReplay.SignalEnvironment.GetJunctionSection(6).JunctionLastRoute);
                }

                void CountTakeover() => takeoverCount++;
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task RejectedSwitchKeepsPlaybackAndFirstSwitchAfterResumeDoesNotPublishAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RejectedSwitchKeepsPlaybackAndFirstSwitchAfterResumeDoesNotPublishAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-junction-resume-");
            CommandJournalRecording recording = null;
            try
            {
                Simulation simulator = await StartJunctionExploreAsync(directory.FullName, Direction.Forward, TestContext.CancellationToken).ConfigureAwait(false);
                TrackCircuitSection split = simulator.SignalEnvironment.GetJunctionSection(3);
                int route = split.JunctionLastRoute;
                IReplayEntry suffix = BeginQueuedReplay(simulator);
                Viewer viewer = CreateTrainRequestViewer(simulator);
                TriggerKey(viewer, UserCommand.GameSwitchBehind, KeyEventType.KeyPressed);
                Assert.IsTrue(simulator.Log.ReplayOwnsInput);
                Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
                Assert.AreEqual(route, split.JunctionLastRoute);
                Assert.IsEmpty(simulator.Log.ReplayHistory);

                simulator.Log.NoteSnapshotResume();
                TriggerKey(viewer, UserCommand.GameSwitchAhead, KeyEventType.KeyPressed);
                Assert.IsFalse(simulator.Log.ReplayOwnsInput);
                Assert.AreEqual(1 - route, split.JunctionLastRoute);
                Assert.IsEmpty(simulator.Log.ReplayHistory.OfType<ReplayEntry<JunctionSwitchRequest>>());
                Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave(Path.Combine(directory.FullName, "resumed" + FileNameExtensions.ReplayFile), simulator.ClockTime));

                CancellationToken token = TestContext.CancellationToken;
                (string JournalPath, string BaselinePath) resumedPair = RetainedPair(directory.FullName, "resumed");
                recording = await simulator.Log.StartRecoverableCommandJournalRecordingAsync(resumedPair.JournalPath, resumedPair.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(simulator), token).ConfigureAwait(false);
                TriggerKey(viewer, UserCommand.GameSwitchAhead, KeyEventType.KeyPressed);
                Assert.AreEqual(route, split.JunctionLastRoute);
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(simulator.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                Simulation journalReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([resumedPair], marker,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(simulator, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(journalReplay, token).ConfigureAwait(false);
                Assert.AreEqual(route, journalReplay.SignalEnvironment.GetJunctionSection(3).JunctionLastRoute);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        private async Task<Simulation> StartJunctionExploreAsync(string contentRoot, Direction direction, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = direction == Direction.Forward
                ? await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false)
                : await fixture.GenerateJunctionApproachFromMainAsync(token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            simulator.Update(0.05);
            return simulator;
        }
    }
}