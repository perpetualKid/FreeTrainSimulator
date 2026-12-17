using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.State;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false, false)]
        [DataRow(true, false)]
        [DataRow(false, true)]
        [DataRow(true, true)]
        public async Task CruiseCabThrottleReplaysTransitionAndNextUpdateAsync(bool combinedHandle, bool transitionOnly)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottleReplaysTransitionAndNextUpdateAsync), [combinedHandle, transitionOnly], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-throttle-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """

                    ORTSCruiseControl (
                        MaxForcePercentUnits ( 1 )
                        UseThrottleAsSpeedSelector ( 1 )
                        UseThrottleInCombinedControl ( 1 )
                        DisableCruiseControlOnThrottleAndZeroForce ( 1 )
                        ZeroSelectedSpeedWhenPassingToThrottleMode ( 1 )
                    )
                    """, combinedHandle ? "Combined_Control ( 0 1 0.5 throttle train )" : string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.CruiseControl.SpeedRegulatorMode = SpeedRegulatorMode.Auto;
                locomotive.CruiseControl.SelectedSpeedMpS = 8;
                locomotive.CruiseControl.DynamicBrakePriority = true;
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                float origin = locomotive.GetCabThrottleInputPosition(combinedHandle);
                Assert.AreEqual(combinedHandle ? 0.5f : 0f, origin);
                if (combinedHandle)
                    Assert.IsLessThan(origin, locomotive.GetCombinedHandleValue(true));
                int takeovers = 0;
                live.Log.SetCruiseCabThrottle(locomotive, float.NaN, combinedHandle, () => takeovers++);
                Assert.AreEqual(0, takeovers);
                Assert.AreEqual(SpeedRegulatorMode.Auto, locomotive.CruiseControl.SpeedRegulatorMode);
                Guid before = Mark();
                float firstPosition = transitionOnly ? origin : 0.25f;
                live.Log.SetCruiseCabThrottle(locomotive, firstPosition, combinedHandle, () => takeovers++);
                float expectedThrottle = transitionOnly ? 0 : combinedHandle ? 0.5f : 0.25f;
                Assert.AreEqual(1, takeovers);
                AssertManualTraction(locomotive, expectedThrottle);
                Guid changed = Mark();
                live.Log.SetCruiseCabThrottle(locomotive, firstPosition, combinedHandle, () => takeovers++);
                Assert.AreEqual(1, takeovers);
                live.Log.SetCruiseCabThrottle(locomotive, combinedHandle ? 0.125f : 0.75f, combinedHandle, () => takeovers++);
                Assert.AreEqual(2, takeovers);
                live.Update(0.125);
                AssertManualTraction(locomotive, 0.75f);
                float liveMuThrottle = locomotive.Train.MUThrottlePercent;
                float liveSpeed = locomotive.SpeedMpS;
                Guid advanced = Mark();
                string standalonePath = Path.Combine(directory.FullName, "standalone" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(standalonePath, new GameSaveState
                {
                    Path = live.PathName,
                    InitialLocation = live.InitialLocation,
                    ProfileSelections = StartupSelections(live),
                    ViewerSaveState = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(locomotive.Train), PlayerLocomotiveIndex = 0 },
                    SimulatorSaveState = await live.Snapshot().ConfigureAwait(false),
                }, token).ConfigureAwait(false);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation beforeReplay = await Replay(before).ConfigureAwait(false);
                Assert.AreEqual(SpeedRegulatorMode.Auto, beforeReplay.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(8f, beforeReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.IsTrue(beforeReplay.PlayerLocomotive.CruiseControl.DynamicBrakePriority);
                Assert.AreEqual(0f, beforeReplay.PlayerLocomotive.ThrottleController.CurrentValue);
                Simulation changedReplay = await Replay(changed).ConfigureAwait(false);
                AssertManualTraction(changedReplay.PlayerLocomotive, expectedThrottle);
                Assert.AreEqual(beforeReplay.ClockTime, changedReplay.ClockTime);
                foreach (int startSegment in new[] { 1, 2 })
                {
                    Simulation advancedReplay = await Replay(advanced, startSegment).ConfigureAwait(false);
                    AssertManualTraction(advancedReplay.PlayerLocomotive, 0.75f);
                    Assert.AreEqual(liveMuThrottle, advancedReplay.PlayerLocomotive.Train.MUThrottlePercent);
                    Assert.AreEqual(liveSpeed, advancedReplay.PlayerLocomotive.SpeedMpS);
                }

                Simulation mismatched = await Stage(changed, 2).ConfigureAwait(false);
                mismatched.PlayerLocomotive.CruiseControl.SelectedSpeedMpS = 9;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, token)).ConfigureAwait(false);
                Assert.AreEqual(SpeedRegulatorMode.Auto, mismatched.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(9f, mismatched.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(0f, mismatched.PlayerLocomotive.ThrottleController.CurrentValue);

                if (combinedHandle && !transitionOnly)
                {
                    Simulation changedSplit = await Stage(changed, 2).ConfigureAwait(false);
                    changedSplit.PlayerLocomotive.CombinedControlSplitPosition = 0.4f;
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changedSplit, token)).ConfigureAwait(false);
                    Assert.AreEqual(SpeedRegulatorMode.Auto, changedSplit.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                    Assert.AreEqual(0f, changedSplit.PlayerLocomotive.ThrottleController.CurrentValue);
                }

                GameSaveState saved = await GameSaveFile.ReadAsync(standalonePath, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Path, saved.InitialLocation);
                await resumed.Restore(saved.SimulatorSaveState).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.ViewerSaveState.PlayerTrainIndex].Cars[saved.ViewerSaveState.PlayerLocomotiveIndex];
                AssertManualTraction(resumed.PlayerLocomotive, 0.75f);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> Stage(Guid marker, int startSegment) => CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, startSegment,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);

                async Task<Simulation> Replay(Guid marker, int startSegment = 1)
                {
                    Simulation replay = await Stage(marker, startSegment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return replay;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }

        [TestMethod]
        public async Task CruiseCabThrottlePreservesForceAndRefusesUnsettledHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseCabThrottlePreservesForceAndRefusesUnsettledHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-handoff-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, """

                    ORTSCruiseControl ( MaxForceSteps ( 8 ) )
                    """, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                locomotive.ThrottleController.AddNotch(0.5f);
                locomotive.ThrottleController.AddNotch(1f);
                locomotive.ThrottleController.SetValue(1f);
                locomotive.CruiseControl.SelectedMaxAccelerationPercent = 25;
                Assert.AreEqual(25f, locomotive.CruiseControl.SelectedMaxAccelerationPercent);

                locomotive.CruiseControl.TrainBrakePriority = true;
                int takeovers = 0;
                live.Log.SetCruiseCabThrottle(locomotive, 1.1f, false, () => takeovers++);
                Assert.AreEqual(0, takeovers);
                locomotive.CruiseControl.TrainBrakePriority = false;

                CommandJournalRecording recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    live.Log.SetCruiseCabThrottle(locomotive, 0.75f, false, () => takeovers++);
                    Assert.AreEqual(1, takeovers);
                    Assert.AreEqual(0.5f, locomotive.ThrottleController.CurrentValue);
                    Assert.AreEqual(0.75f, locomotive.ThrottleController.IntermediateValue);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                    Assert.IsTrue(recording.RecordingActive);
                    Assert.IsFalse(File.Exists(successor.JournalPath));
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root], marker, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(25f, replay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                    Assert.AreEqual(0.5f, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                    Assert.AreEqual(0.75f, replay.PlayerLocomotive.ThrottleController.IntermediateValue);
                }
                finally
                {
                    await recording.StopAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                directory.Delete(true);
            }
        }

        private static void AssertManualTraction(MSTSLocomotive locomotive, float expectedThrottle)
        {
            Assert.AreEqual(SpeedRegulatorMode.Manual, locomotive.CruiseControl.SpeedRegulatorMode);
            Assert.AreEqual(0f, locomotive.CruiseControl.SelectedSpeedMpS);
            Assert.AreEqual(0f, locomotive.CruiseControl.SelectedMaxAccelerationPercent);
            Assert.IsFalse(locomotive.CruiseControl.DynamicBrakePriority);
            Assert.IsFalse(locomotive.CruiseControl.SkipThrottleDisplay);
            Assert.AreEqual(expectedThrottle, locomotive.ThrottleController.CurrentValue);
            Assert.AreEqual(expectedThrottle, locomotive.ThrottleController.IntermediateValue);
            Assert.AreEqual(-1f, locomotive.DynamicBrakePercent);
            Assert.AreEqual(0f, locomotive.TrainBrakeController.CurrentValue);
        }
    }
}