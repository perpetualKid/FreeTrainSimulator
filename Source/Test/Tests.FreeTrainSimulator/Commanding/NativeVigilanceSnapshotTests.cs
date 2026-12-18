using System;
using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.ControlSystems;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void OlderTrainControlSnapshotLayoutsDecodeWithoutBuiltInVigilance(bool indexedControls)
        {
            byte[] scriptBytes = [3, 5, 7];
            ImmutableDictionary<int, bool> switches = ImmutableDictionary<int, bool>.Empty.Add(4, true);
            ImmutableDictionary<int, bool> buttons = ImmutableDictionary<int, bool>.Empty.Add(2, false);
            byte[] serialized = indexedControls
                ? MemoryPackSerializer.Serialize(new PreVigilanceTrainControlSnapshot
                {
                    ScriptName = "Example.cs",
                    ScriptState = new ReadOnlySequence<byte>(scriptBytes),
                    IndexedSwitches = switches,
                    IndexedLatchedButtons = buttons,
                })
                : MemoryPackSerializer.Serialize(new MinimalTrainControlSnapshot
                {
                    ScriptName = "Example.cs",
                    ScriptState = new ReadOnlySequence<byte>(scriptBytes),
                });

            ScriptedTrainControlSystemSaveState restored = MemoryPackSerializer.Deserialize<ScriptedTrainControlSystemSaveState>(serialized);
            Assert.AreEqual("Example.cs", restored.ScriptName);
            Assert.AreSequenceEqual(scriptBytes, restored.ScriptState.ToArray());
            Assert.IsNull(restored.BuiltInVigilance);
            if (indexedControls)
            {
                Assert.HasCount(1, restored.IndexedSwitches);
                Assert.IsTrue(restored.IndexedSwitches[4]);
                Assert.HasCount(1, restored.IndexedLatchedButtons);
                Assert.IsFalse(restored.IndexedLatchedButtons[2]);
            }
            else
            {
                Assert.IsNull(restored.IndexedSwitches);
                Assert.IsNull(restored.IndexedLatchedButtons);
            }
        }

        [TestMethod]
        public async Task CabThrottleDragPreservesVigilanceThresholdAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabThrottleDragPreservesVigilanceThresholdAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-throttle-drag-");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content"), TractionSwitchDevice.None, false, true).ConfigureAwait(false);
                live.UserSettings.Alerter = true;
                live.UserSettings.AlerterExternal = true;
                live.Log.SetLiveCabOccupancy(false);
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.PlayerLocomotive.SetThrottleValue(0.4f);
                for (int step = 0; step < 20; step++)
                    live.Update(0.125);
                Assert.IsTrue(live.PlayerLocomotive.TrainControlSystem.VigilanceAlarm);

                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                live.PlayerLocomotive.SetThrottleValue(0.45f);
                live.Update(0);
                Guid smallDrag = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(smallDrag));
                Assert.AreEqual(0.45f, live.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.IsTrue(live.PlayerLocomotive.TrainControlSystem.VigilanceAlarm, "A sub-threshold drag must not acknowledge the alarm.");

                live.PlayerLocomotive.SetThrottleValue(0.65f);
                int manualEntryCount = live.Log.ReplayHistory.Count;
                live.PlayerLocomotive.SetThrottleValue(0.65f);
                Assert.HasCount(manualEntryCount, live.Log.ReplayHistory, "Repeating a settled drag must not add another replay entry.");
                live.Update(0.125);
                Guid largeDrag = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(largeDrag));
                Assert.AreEqual(0.65f, live.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.IsFalse(live.PlayerLocomotive.TrainControlSystem.VigilanceAlarm, "A significant drag must acknowledge the alarm.");
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int start in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(smallDrag, start, 0.45f, true).ConfigureAwait(false);
                    await AssertMarkerAsync(largeDrag, start, 0.65f, false).ConfigureAwait(false);
                }

                async Task AssertMarkerAsync(Guid marker, int startSegment, float throttle, bool alarm)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, startSegment,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    Assert.AreEqual(throttle, replay.PlayerLocomotive.ThrottleController.CurrentValue);
                    Assert.AreEqual(throttle, replay.PlayerLocomotive.ThrottleController.IntermediateValue);
                    Assert.AreEqual(alarm, replay.PlayerLocomotive.TrainControlSystem.VigilanceAlarm);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
        private sealed partial class MinimalTrainControlSnapshot
        {
            public string ScriptName { get; init; }
            public ReadOnlySequence<byte> ScriptState { get; init; }
        }

        [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
        private sealed partial class PreVigilanceTrainControlSnapshot
        {
            public string ScriptName { get; init; }
            public ReadOnlySequence<byte> ScriptState { get; init; }
            public ImmutableDictionary<int, bool> IndexedSwitches { get; init; }
            public ImmutableDictionary<int, bool> IndexedLatchedButtons { get; init; }
        }

        [TestMethod]
        [DataRow(0.125)]
        [DataRow(0.0625)]
        public async Task ExploreOriginReplayMatchesVigilanceAtMarkerAsync(double liveStep)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreOriginReplayMatchesVigilanceAtMarkerAsync), [liveStep], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"vigilance-marker-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory, "Content"), TractionSwitchDevice.None, false, true).ConfigureAwait(false);
                live.UserSettings.Alerter = true;
                live.UserSettings.AlerterExternal = true;
                live.Log.SetLiveCabOccupancy(false);
                (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                Guid beforeZero = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(beforeZero);
                BuiltInVigilanceSaveState initial = (await live.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                live.Update(0);
                Guid afterZero = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(afterZero);
                BuiltInVigilanceSaveState afterUpdate = (await live.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                Assert.AreNotEqual(initial, afterUpdate, "The zero-duration update must change the monitor state at the same clock.");

                for (double elapsed = 0; elapsed < 2.5; elapsed += liveStep)
                    live.Update(liveStep);
                Guid checkpoint = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(checkpoint);
                BuiltInVigilanceSaveState expected = (await live.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                Assert.IsTrue(expected.AlarmDisplay);

                ScriptedTrainControlSystem controls = live.PlayerLocomotive.TrainControlSystem;
                live.Log.SetAlerterButton(true);
                live.Log.SetAlerterButton(false);
                Assert.IsTrue(recording.RecordingActive, "External-vigilance acknowledgement must not stop recording.");
                live.Update(0);
                Assert.IsFalse(controls.VigilanceAlarm);
                Guid acknowledged = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(acknowledged);
                double acknowledgedClock = live.ClockTime;
                BuiltInVigilanceSaveState acknowledgedState = (await controls.Snapshot().ConfigureAwait(false)).BuiltInVigilance;

                AdvanceUntil(() => controls.VigilanceEmergency);
                Assert.IsTrue(live.PlayerLocomotive.TrainBrakeController.TCSEmergencyBraking);
                Guid emergency = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(emergency);
                double emergencyClock = live.ClockTime;
                BuiltInVigilanceSaveState emergencyState = (await controls.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                live.Log.SetAlerterButton(true);
                AdvanceUntil(() => !controls.VigilanceEmergency);
                live.Log.SetAlerterButton(false);

                (Guid hornMarker, double hornClock, BuiltInVigilanceSaveState hornState) = await AcknowledgeWarningAsync(() =>
                {
                    live.Log.SetCabButton(CabButton.Horn, true, CabButtonSource.DrivingCommand, static () => { });
                    live.Log.SetCabButton(CabButton.Horn, false, CabButtonSource.DrivingCommand, static () => { });
                }).ConfigureAwait(false);
                (Guid resetMarker, double resetClock, BuiltInVigilanceSaveState resetState) = await AcknowledgeWarningAsync(() =>
                    live.Log.ResetLiveCabVigilance(live.PlayerLocomotive)).ConfigureAwait(false);

                live.Log.SetLiveCabOccupancy(true);
                live.Log.ResetLiveCabVigilance(live.PlayerLocomotive);
                live.Update(0.093);
                Assert.IsFalse(live.PlayerLocomotive.TrainBrakeController.TCSEmergencyBraking);
                Guid released = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(released);
                BuiltInVigilanceSaveState releasedState = (await controls.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertMarkerAsync(beforeZero, acknowledgedClock - 2.5, initial, false).ConfigureAwait(false);
                await AssertMarkerAsync(afterZero, acknowledgedClock - 2.5, afterUpdate, false).ConfigureAwait(false);
                await AssertMarkerAsync(checkpoint, acknowledgedClock, expected, false).ConfigureAwait(false);
                await AssertMarkerAsync(acknowledged, acknowledgedClock, acknowledgedState, false).ConfigureAwait(false);
                await AssertMarkerAsync(emergency, emergencyClock, emergencyState, false).ConfigureAwait(false);
                await AssertMarkerAsync(hornMarker, hornClock, hornState, false).ConfigureAwait(false);
                await AssertMarkerAsync(resetMarker, resetClock, resetState, false).ConfigureAwait(false);
                await AssertMarkerAsync(released, live.ClockTime, releasedState, true).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync([root], released,
                    async (selections, cancellation) =>
                    {
                        Simulation mismatched = await InitializeRetainedRecoveryAsync(live, selections, cancellation).ConfigureAwait(false);
                        mismatched.UserSettings.AlerterExternal = false;
                        return mismatched;
                    }, token)).ConfigureAwait(false);

                async Task<(Guid Marker, double Clock, BuiltInVigilanceSaveState State)> AcknowledgeWarningAsync(Action acknowledge)
                {
                    AdvanceUntil(() => controls.VigilanceAlarm);
                    acknowledge();
                    live.Update(0);
                    Assert.IsFalse(controls.VigilanceAlarm);
                    Assert.IsFalse(controls.AlerterButtonPressed);
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return (marker, live.ClockTime, (await controls.Snapshot().ConfigureAwait(false)).BuiltInVigilance);
                }

                void AdvanceUntil(Func<bool> reached)
                {
                    for (int tick = 0; tick < 160 && !reached(); tick++)
                        live.Update(tick % 2 == 0 ? 0.091 : 0.063);
                    Assert.IsTrue(reached());
                }

                async Task AssertMarkerAsync(Guid id, double clock, BuiltInVigilanceSaveState state, bool insideCab)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([root], id,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Complete, replayed.Log.Status);
                    Assert.AreEqual(clock, replayed.ClockTime);
                    Assert.AreEqual(insideCab, replayed.PlayerIsInCab);
                    Assert.AreEqual(state.EmergencyDisplay, replayed.PlayerLocomotive.TrainBrakeController.TCSEmergencyBraking);
                    BuiltInVigilanceSaveState actual = (await replayed.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                    Assert.AreEqual(state, actual);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ExploreRecoveryPreservesVigilanceAlarmAcrossHandoffAsync(bool emergency)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreRecoveryPreservesVigilanceAlarmAcrossHandoffAsync), [emergency], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string directory = $"vigilance-handoff-{Guid.NewGuid():N}";
            Directory.CreateDirectory(directory);
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory, "Content"), TractionSwitchDevice.None, false, true).ConfigureAwait(false);
                live.UserSettings.Alerter = true;
                live.UserSettings.AlerterExternal = true;
                live.Log.SetLiveCabOccupancy(false);
                (string JournalPath, string BaselinePath) root = RetainedPair(directory, "root");
                (string JournalPath, string BaselinePath) tip = RetainedPair(directory, "tip");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                const double step = 0.125;
                for (int tick = 0; tick < (emergency ? 44 : 20); tick++)
                    live.Update(step);
                ScriptedTrainControlSystem controls = live.PlayerLocomotive.TrainControlSystem;
                Assert.AreEqual(!emergency, controls.VigilanceAlarm);
                Assert.AreEqual(emergency, controls.VigilanceEmergency);
                BuiltInVigilanceSaveState handoffState = (await controls.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                Guid predecessorMarker = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(predecessorMarker);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);
                double handoff = live.ClockTime;
                for (int tick = 0; tick < 24; tick++)
                    live.Update(step);
                Assert.IsTrue(live.PlayerLocomotive.TrainControlSystem.VigilanceEmergency);
                Guid successorMarker = Guid.NewGuid();
                live.Log.CaptureJournalSaveMarker(successorMarker);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                (Simulation recovered, _) = await CommandLog.RecoverCommandJournalAsync([root, tip], 0,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                Assert.AreEqual(handoff, recovered.ClockTime);
                Assert.AreEqual(handoffState, (await recovered.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance);
                Assert.AreEqual(emergency, recovered.PlayerLocomotive.TrainBrakeController.TCSEmergencyBraking);
                await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                Assert.AreEqual(ReplayPlaybackState.Cutoff, recovered.Log.Status);
                Assert.AreEqual(live.ClockTime, recovered.ClockTime);
                BuiltInVigilanceSaveState observed = (await recovered.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                Assert.IsTrue(recovered.PlayerLocomotive.TrainControlSystem.VigilanceEmergency,
                    $"Recovered {recovered.GameTime:R}s, in cab {recovered.PlayerIsInCab}, vigilance {observed}");

                Simulation exact = await CommandLog.ReplayCommandJournalToMarkerAsync([root, tip], successorMarker, null, 2,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                Assert.AreEqual(handoff, exact.ClockTime);
                await CommandJournalRecovery.AdvanceToMarkerAsync(exact, token).ConfigureAwait(false);
                Assert.AreEqual(live.ClockTime, exact.ClockTime);
                Assert.AreEqual((await controls.Snapshot().ConfigureAwait(false)).BuiltInVigilance,
                    (await exact.PlayerLocomotive.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync([root, tip], predecessorMarker, null, 2,
                    (_, _) => throw new AssertFailedException("A checkpoint after the marker must not initialize a simulator."), token)).ConfigureAwait(false);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        [TestMethod]
        public async Task ExploreMovingVigilancePenaltyMatchesExactMarkerFromOriginAndCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ExploreMovingVigilancePenaltyMatchesExactMarkerFromOriginAndCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            await AssertMovingVigilanceMarkerAsync(null).ConfigureAwait(false);
        }

        [TestMethod]
        [CICondition(ConditionMode.Exclude, IgnoreMessage = "The fresh-process verifier smoke test runs only in local development.")]
        [Timeout(120000, CooperativeCancellation = true)]
        public async Task SimulatorVerifierMatchesMovingVigilanceMarkerInFreshProcessesAsync()
        {
            string executable = ResolveVerifierExecutable();
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SimulatorVerifierMatchesMovingVigilanceMarkerInFreshProcessesAsync), [], TestContext).ConfigureAwait(false))
                return;

            await AssertMovingVigilanceMarkerAsync(executable).ConfigureAwait(false);
        }

        private async Task AssertMovingVigilanceMarkerAsync(string verifierExecutable)
        {
            CancellationToken token = TestContext.CancellationToken;
            Guid sessionId = Guid.NewGuid();
            string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
            string directory = Path.Combine(dataRoot, "Recovery", sessionId.ToString("N"));
            string profileName = "VerifierVigilance" + sessionId.ToString("N");
            Directory.CreateDirectory(directory);
            CommandJournalRecording recording = null;
            try
            {
                global::FreeTrainSimulator.Common.Calc.StaticRandom.MakeDeterministic();
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory, "Content"), TractionSwitchDevice.None, false, true, 3, profileName).ConfigureAwait(false);
                live.UserSettings.Alerter = true;
                live.UserSettings.AlerterExternal = true;
                if (verifierExecutable != null)
                    await PersistVerifierExploreProfileAsync(live, dataRoot, token).ConfigureAwait(false);
                live.Log.SetLiveCabOccupancy(true);
                (string JournalPath, string BaselinePath) root = RetainedPair(directory, "0001");
                (string JournalPath, string BaselinePath) tip = RetainedPair(directory, "0002");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                MSTSLocomotive locomotive = live.PlayerLocomotive;
                Assert.IsTrue(locomotive.TryHandleRecordedReverserKey(true, static () => { }));
                locomotive.SetTrainBrakeValue(0);
                locomotive.SetThrottlePercentWithSound(80);
                Assert.IsTrue(recording.RecordingActive, "Driving inputs must remain journaled.");
                for (int tick = 0; tick < 32; tick++)
                {
                    live.Update(0.125);
                    live.Update(0.25);
                }

                live.Log.SetLiveCabOccupancy(false);
                ScriptedTrainControlSystem controls = locomotive.TrainControlSystem;
                for (int tick = 0; tick < 32 && !controls.VigilanceAlarm; tick++)
                    live.Update(tick % 2 == 0 ? 0.125 : 0.0625);
                Assert.IsTrue(controls.VigilanceAlarm, "The retained checkpoint must start during an active warning.");
                Assert.IsGreaterThan(0.05f, locomotive.Train.SpeedMpS, "The retained checkpoint must start with a moving train.");
                double handoffClock = live.ClockTime;
                double handoffGameTime = live.GameTime;
                WorldLocation handoffFront = locomotive.Train.FrontLocation;
                float warningPipePressure = locomotive.BrakeSystem.BrakeLine1PressurePSI;
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);

                for (int tick = 0; tick < 48 && !controls.VigilanceEmergency; tick++)
                    live.Update(tick % 2 == 0 ? 0.0625 : 0.125);
                Assert.IsTrue(controls.VigilanceEmergency, "The built-in monitor must trigger emergency braking without input.");
                live.Update(0.125);
                live.Update(0.0625);
                VigilanceMarkerObservation penalty = ObserveMarker(live);
                Assert.IsTrue(penalty.Vigilance.EmergencyDisplay);
                Assert.IsGreaterThan(0.0, penalty.Vigilance.PenaltyTimerOffset.GetValueOrDefault(), "The penalty timer must be running at the marker.");
                Assert.IsTrue(penalty.EmergencyDemand);
                Assert.IsLessThan(warningPipePressure - 0.1f, penalty.PipePressure, "The vigilance penalty must lower brake-pipe pressure.");
                Assert.IsGreaterThan(0.05f, penalty.Speed, "The uninterrupted train must still be moving at the marker.");
                Assert.IsGreaterThan(0.1f, WorldLocation.GetDistanceVector(handoffFront, penalty.Front).Length(), "The train front must move after the checkpoint.");

                live.Log.SetAlerterButton(true);
                for (int tick = 0; tick < 96 && controls.VigilanceEmergency; tick++)
                    live.Update(tick % 2 == 0 ? 0.125 : 0.0625);
                live.Log.SetAlerterButton(false);
                live.Update(0.0625);
                VigilanceMarkerObservation released = ObserveMarker(live);
                Assert.IsFalse(released.Vigilance.EmergencyDisplay);
                Assert.IsFalse(released.EmergencyDemand);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                if (verifierExecutable == null)
                {
                    foreach (VigilanceMarkerObservation expected in new[] { penalty, released })
                    {
                        await AssertReplayAsync(1, "Origin", expected).ConfigureAwait(false);
                        await AssertReplayAsync(2, "Retained checkpoint", expected).ConfigureAwait(false);
                    }
                }
                else
                {
                    string[] paths = [root.JournalPath, root.BaselinePath, tip.JournalPath, tip.BaselinePath];
                    byte[][] original = new byte[paths.Length][];
                    for (int index = 0; index < paths.Length; index++)
                        original[index] = await File.ReadAllBytesAsync(paths[index], token).ConfigureAwait(false);
                    foreach (VigilanceMarkerObservation expected in new[] { penalty, released })
                    {
                        await AssertVerifierAsync(1, expected).ConfigureAwait(false);
                        await AssertVerifierAsync(2, expected).ConfigureAwait(false);
                    }
                    for (int index = 0; index < paths.Length; index++)
                    {
                        byte[] retained = await File.ReadAllBytesAsync(paths[index], token).ConfigureAwait(false);
                        Assert.AreSequenceEqual(original[index], retained, Path.GetFileName(paths[index]));
                    }
                }

                async Task AssertVerifierAsync(int startSegment, VigilanceMarkerObservation expected)
                {
                    VerifierProcessResult result = await RunVerifierProcessAsync(verifierExecutable, directory,
                        ["inspect-marker", sessionId.ToString("N"), "--checkpoint", expected.Marker.ToString("D"),
                            "--from-segment", startSegment.ToString(CultureInfo.InvariantCulture), "--profile", profileName,
                            "--data-root", Path.GetRelativePath(directory, dataRoot), "--json"], token).ConfigureAwait(false);
                    Assert.AreEqual(0, result.ExitCode, result.StandardOutput);
                    Assert.AreEqual(string.Empty, result.StandardError);
                    using (JsonDocument report = JsonDocument.Parse(result.StandardOutput))
                    {
                        Assert.AreEqual("fts-verify/marker-v1", report.RootElement.GetProperty("schema").GetString());
                        Assert.AreEqual("inspected", report.RootElement.GetProperty("outcome").GetString());
                        JsonElement actual = report.RootElement.GetProperty("actual");
                        Assert.AreEqual(expected.Marker, actual.GetProperty("checkpointId").GetGuid());
                        Assert.AreEqual(expected.Clock, actual.GetProperty("clock").GetDouble());
                        Assert.AreEqual(expected.GameTime, actual.GetProperty("gameTime").GetDouble());
                        BuiltInVigilanceSaveState vigilance = actual.GetProperty("vigilance").Deserialize<BuiltInVigilanceSaveState>(JsonSerializerOptions.Web);
                        Assert.AreEqual(expected.Vigilance, vigilance);
                        Assert.AreEqual(expected.EmergencyDemand, actual.GetProperty("tcsEmergencyBraking").GetBoolean());
                        Assert.AreEqual(expected.Speed, actual.GetProperty("speedMetersPerSecond").GetSingle(), 0.0001f);
                        Assert.AreEqual(expected.Front.TileX, actual.GetProperty("tileX").GetInt32());
                        Assert.AreEqual(expected.Front.TileZ, actual.GetProperty("tileZ").GetInt32());
                        Assert.AreEqual(expected.Front.Location.X, actual.GetProperty("x").GetSingle(), 0.001f);
                        Assert.AreEqual(expected.Front.Location.Y, actual.GetProperty("y").GetSingle(), 0.001f);
                        Assert.AreEqual(expected.Front.Location.Z, actual.GetProperty("z").GetSingle(), 0.001f);
                        Assert.AreEqual(expected.Brake, actual.GetProperty("brake").GetSingle(), 0.001f);
                        Assert.AreEqual(expected.PipePressure, actual.GetProperty("brakePipePsi").GetSingle(), 0.001f);
                    }
                }

                async Task AssertReplayAsync(int startSegment, string source, VigilanceMarkerObservation expected)
                {
                    Simulation replayed = await CommandLog.ReplayCommandJournalToMarkerAsync([root, tip], expected.Marker, sessionId, startSegment,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    if (startSegment == 2)
                    {
                        Assert.AreEqual(handoffClock, replayed.ClockTime, source);
                        Assert.AreEqual(handoffGameTime, replayed.GameTime, source);
                    }
                    else
                        Assert.IsLessThan(handoffClock, replayed.ClockTime, source);

                    await CommandJournalRecovery.AdvanceToMarkerAsync(replayed, token).ConfigureAwait(false);
                    Assert.AreEqual(ReplayPlaybackState.Complete, replayed.Log.Status, source);
                    Assert.AreEqual(expected.Clock, replayed.ClockTime, source);
                    Assert.AreEqual(expected.GameTime, replayed.GameTime, source);
                    Assert.IsFalse(replayed.PlayerIsInCab, source);
                    MSTSLocomotive actual = replayed.PlayerLocomotive;
                    BuiltInVigilanceSaveState actualVigilance = (await actual.TrainControlSystem.Snapshot().ConfigureAwait(false)).BuiltInVigilance;
                    Assert.AreEqual(expected.Vigilance, actualVigilance, source);
                    Assert.AreEqual(expected.EmergencyDemand, actual.TrainBrakeController.TCSEmergencyBraking, source);
                    Assert.AreEqual(expected.Speed, actual.Train.SpeedMpS, 0.0001f, $"{source}: train speed (m/s)");
                    Assert.AreEqual(0f, WorldLocation.GetDistanceVector(expected.Front, actual.Train.FrontLocation).Length(), 0.001f, $"{source}: train-front position (m)");
                    Assert.AreEqual(expected.Brake, actual.TrainBrakeController.CurrentValue, 0.001f, $"{source}: train-brake controller");
                    Assert.AreEqual(expected.PipePressure, actual.BrakeSystem.BrakeLine1PressurePSI, 0.001f, $"{source}: brake-pipe pressure (psi)");
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                Directory.Delete(directory, recursive: true);
            }
        }

        private static VigilanceMarkerObservation ObserveMarker(Simulation simulation)
        {
            Guid marker = Guid.NewGuid();
            Assert.IsTrue(simulation.Log.CaptureJournalSaveMarker(marker));
            MSTSLocomotive locomotive = simulation.PlayerLocomotive;
            return new VigilanceMarkerObservation
            {
                Marker = marker,
                Clock = simulation.ClockTime,
                GameTime = simulation.GameTime,
                Vigilance = locomotive.TrainControlSystem.CaptureBuiltInVigilance(),
                Front = locomotive.Train.FrontLocation,
                Speed = locomotive.Train.SpeedMpS,
                Brake = locomotive.TrainBrakeController.CurrentValue,
                PipePressure = locomotive.BrakeSystem.BrakeLine1PressurePSI,
                EmergencyDemand = locomotive.TrainBrakeController.TCSEmergencyBraking,
            };
        }

        private sealed record VigilanceMarkerObservation
        {
            public required Guid Marker { get; init; }
            public required double Clock { get; init; }
            public required double GameTime { get; init; }
            public required BuiltInVigilanceSaveState Vigilance { get; init; }
            public required WorldLocation Front { get; init; }
            public required float Speed { get; init; }
            public required float Brake { get; init; }
            public required float PipePressure { get; init; }
            public required bool EmergencyDemand { get; init; }
        }

        [TestMethod]
        public async Task BuiltInVigilanceSnapshotRestoresTimersAndPublishedAlarmsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(BuiltInVigilanceSnapshotRestoresTimersAndPublishedAlarmsAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.UserSettings.Alerter = true;
            simulator.UserSettings.AlerterExternal = true;
            simulator.PlayerIsInCab = false;

            ScriptedTrainControlSystem ConfiguredTcs()
            {
                ScriptedTrainControlSystem tcs = new ScriptedTrainControlSystem(simulator.PlayerLocomotive);
                const string monitor = """
                    ( MonitoringDeviceAlarmTimeLimit ( 2s ) MonitoringDeviceMonitorTimeLimit ( 5s )
                      MonitoringDevicePenaltyTimeLimit ( 4s ) MonitoringDeviceResetOnZeroSpeed ( 0 )
                      MonitoringDeviceResetOnResetButton ( 1 ) )
                    """;
                using (MemoryStream stream = new MemoryStream(Encoding.UTF8.GetBytes(monitor)))
                using (STFReader reader = new STFReader(stream, "synthetic-vigilance.eng", Encoding.UTF8, false))
                {
                    tcs.Parse("engine(vigilancemonitor", reader);
                }
                return tcs;
            }

            static async Task<ScriptedTrainControlSystemSaveState> RoundTripAsync(ScriptedTrainControlSystem tcs)
            {
                return MemoryPackSerializer.Deserialize<ScriptedTrainControlSystemSaveState>(
                    MemoryPackSerializer.Serialize(await tcs.Snapshot().ConfigureAwait(false)));
            }

            void SetGameTime(double time) => typeof(Simulation).GetProperty(nameof(Simulation.GameTime)).SetValue(simulator, time);

            void AssertAlarms(ScriptedTrainControlSystem tcs, bool alarm, bool emergency, bool sound)
            {
                Assert.AreEqual(alarm, tcs.VigilanceAlarm);
                Assert.AreEqual(emergency, tcs.VigilanceEmergency);
                Assert.AreEqual(sound, simulator.PlayerLocomotive.AlerterSnd);
            }

            SetGameTime(10);
            ScriptedTrainControlSystem live = ConfiguredTcs();
            live.Initialize();
            live.Update(0);
            SetGameTime(12);
            ScriptedTrainControlSystemSaveState dueAlarm = await RoundTripAsync(live).ConfigureAwait(false);
            Assert.AreEqual(0.0, dueAlarm.BuiltInVigilance.AlarmTimerOffset);
            Assert.IsNull(dueAlarm.BuiltInVigilance.EmergencyTimerOffset);
            Assert.IsNull(dueAlarm.BuiltInVigilance.PenaltyTimerOffset);

            ScriptedTrainControlSystem restored = ConfiguredTcs();
            await restored.Restore(dueAlarm).ConfigureAwait(false);
            SetGameTime(20);
            restored.Initialize();
            AssertAlarms(restored, false, false, false);
            restored.Update(0);
            AssertAlarms(restored, true, false, true);

            SetGameTime(20.5);
            restored.Update(0);
            SetGameTime(21);
            ScriptedTrainControlSystemSaveState activeWarning = await RoundTripAsync(restored).ConfigureAwait(false);
            Assert.AreEqual(2.5, activeWarning.BuiltInVigilance.EmergencyTimerOffset);

            // Acknowledgement changes the phase now, but publishes the alarm off on the next tick.
            restored.AlerterReset();
            ScriptedTrainControlSystemSaveState justAcknowledged = await RoundTripAsync(restored).ConfigureAwait(false);
            Assert.IsNull(justAcknowledged.BuiltInVigilance.EmergencyTimerOffset);
            restored.Update(0);
            AssertAlarms(restored, false, false, false);
            await restored.Restore(justAcknowledged).ConfigureAwait(false);
            AssertAlarms(restored, true, false, true);
            restored.Update(0);
            AssertAlarms(restored, false, false, false);

            SetGameTime(100);
            await restored.Restore(activeWarning).ConfigureAwait(false);
            SetGameTime(102.25);
            restored.Update(0);
            AssertAlarms(restored, true, false, true);
            SetGameTime(102.5);
            restored.Update(0);
            AssertAlarms(restored, false, true, true);
            Assert.IsTrue(simulator.PlayerLocomotive.TrainBrakeController.TCSFullServiceBraking);

            SetGameTime(102.75);
            restored.Update(0);
            SetGameTime(107);
            restored.Update(0);
            ScriptedTrainControlSystemSaveState overduePenalty = await RoundTripAsync(restored).ConfigureAwait(false);
            Assert.AreEqual(-0.25, overduePenalty.BuiltInVigilance.PenaltyTimerOffset);
            Assert.IsNull(overduePenalty.BuiltInVigilance.AlarmTimerOffset);

            SetGameTime(200);
            await restored.Restore(overduePenalty).ConfigureAwait(false);
            AssertAlarms(restored, false, true, true);
            BuiltInVigilanceSaveState rebasedPenalty = (await RoundTripAsync(restored).ConfigureAwait(false)).BuiltInVigilance;
            Assert.AreEqual(-0.25, rebasedPenalty.PenaltyTimerOffset);
            restored.AlerterPressed(true);
            restored.Update(0);
            restored.AlerterPressed(false);
            AssertAlarms(restored, false, false, false);
            Assert.IsFalse(simulator.PlayerLocomotive.TrainBrakeController.TCSFullServiceBraking);
        }
    }
}