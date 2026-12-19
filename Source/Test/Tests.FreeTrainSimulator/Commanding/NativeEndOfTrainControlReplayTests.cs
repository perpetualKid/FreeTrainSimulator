using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Recovery;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks.SubSystems;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task FittedEndOfTrainJournalReplaysFromOriginAndSuccessorAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(FittedEndOfTrainJournalReplaysFromOriginAndSuccessorAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateEndOfTrainExploreAsync(directory.FullName, token).ConfigureAwait(false);
                EndOfTrainDevice device = live.OriginalPlayerTrain.EndOfTrainDevice;
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) tip = RetainedPair(directory.FullName, "tip");
                (string JournalPath, string BaselinePath) rejected = RetainedPair(directory.FullName, "rejected");
                int rootOccupationBytes = await JournalOccupationPayloadSizeAsync(live).ConfigureAwait(false);
                Guid sessionId = Guid.NewGuid();
                int displayId = device.ID;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                Assert.AreEqual(EndOfTrainState.Disarmed, device.State);
                Guid beforeTest = Capture().Marker;
                live.Log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, static () => Assert.Fail("A rejected request must not take over."));
                Request(EndOfTrainControl.CommTest);
                live.Update(0.375);
                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) comm = Capture();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Request(EndOfTrainControl.Disarm);
                double handoffGameTime = live.GameTime;
                int tipOccupationBytes = await JournalOccupationPayloadSizeAsync(live).ConfigureAwait(false);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, tip.JournalPath, tip.BaselinePath, token).ConfigureAwait(false);

                Request(EndOfTrainControl.CommTest);
                AdvanceEndOfTrainClock(live, device.CommTestDelayS + 0.125, 0.25);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, device.State);
                AdvanceEndOfTrainClock(live, device.LocalTestDelayS - 0.25, 0.25);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, device.State);
                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) local = Capture();
                live.Update(0.125);
                Assert.AreEqual(EndOfTrainState.ArmNow, device.State);
                Request(EndOfTrainControl.ArmTwoWay);
                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) armed = Capture();
                Request(EndOfTrainControl.EmergencyBrake);
                Assert.IsTrue(device.EOTEmergencyBrakingOn);
                Assert.IsFalse(device.BrakeSystem.AngleCockBOpen);
                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) latched = Capture();
                AdvanceEndOfTrainClock(live, 0.5, 0.125);
                Assert.IsTrue(device.BrakeSystem.AngleCockBOpen);
                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) braking = Capture();
                Request(EndOfTrainControl.EmergencyBrake);
                live.Update(0.125);
                Assert.IsFalse(device.BrakeSystem.AngleCockBOpen);
                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) released = Capture();
                Request(EndOfTrainControl.EmergencyBrake);
                Request(EndOfTrainControl.Disarm);
                Assert.IsTrue(device.EOTEmergencyBrakingOn);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, rejected.JournalPath, rejected.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                await AssertMarkerAsync(comm, 1).ConfigureAwait(false);
                foreach (int start in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(local, start).ConfigureAwait(false);
                    await AssertMarkerAsync(armed, start).ConfigureAwait(false);
                    await AssertMarkerAsync(latched, start).ConfigureAwait(false);
                    await AssertMarkerAsync(braking, start).ConfigureAwait(false);
                    await AssertMarkerAsync(released, start).ConfigureAwait(false);
                }

                Simulation invalidReceiver = await CommandLog.ReplayCommandJournalToMarkerAsync([root, tip], local.Marker, sessionId, 2, (selections, cancellation) 
                    => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                EndOfTrainDevice invalidDevice = invalidReceiver.OriginalPlayerTrain.EndOfTrainDevice;
                invalidDevice.InitializeLevel();
                InvalidDataException dispatchError = await Assert.ThrowsExactlyAsync<InvalidDataException>(async() => await CommandJournalRecovery.AdvanceToMarkerAsync(invalidReceiver, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.Contains("required arming state", dispatchError.Message);
                Assert.AreEqual(EndOfTrainState.ArmedTwoWay, invalidDevice.State);

                byte[] inconsistentBaseline = await File.ReadAllBytesAsync(tip.BaselinePath, token).ConfigureAwait(false);
                int digestOffset = inconsistentBaseline.Length - SHA256.HashSizeInBytes;
                byte[] originalClock = MemoryPackSerializer.Serialize<double?>(handoffGameTime);
                const int emptySignalCheckpointBytes = 1; // Null MemoryPack object header on this signal-free route.
                int dieselStateBytes = 2 * MemoryPackSerializer.Serialize<float?>(0f).Length + MemoryPackSerializer.Serialize<TractionCutOffRelayState?>(null).Length + MemoryPackSerializer.Serialize<double?>(null).Length + 1;
                int authoredActivityDigestBytes = MemoryPackSerializer.Serialize(default(ImmutableArray<byte>)).Length;
                int weatherBytes = ExploreWeatherBaselineMemberSize();
                const int slipperyTrackCapabilityBytes = sizeof(bool);
                int clockOffset = digestOffset - tipOccupationBytes - originalClock.Length - emptySignalCheckpointBytes - dieselStateBytes - authoredActivityDigestBytes - weatherBytes - slipperyTrackCapabilityBytes;
                Assert.IsTrue(inconsistentBaseline.AsSpan(clockOffset, originalClock.Length).SequenceEqual(originalClock));
                MemoryPackSerializer.Serialize<double?>(handoffGameTime + 1).CopyTo(inconsistentBaseline, clockOffset);
                int headerLength = RecoveryBaselineHeaderCodec.EncodeWithoutSummary().Length;
                SHA256.HashData(inconsistentBaseline.AsSpan(headerLength, digestOffset - headerLength), inconsistentBaseline.AsSpan(digestOffset));
                await File.WriteAllBytesAsync(tip.BaselinePath, inconsistentBaseline, token).ConfigureAwait(false);
                InvalidDataException clockError = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync(
                    [root, tip], local.Marker, sessionId, 2, (_, _) => throw new AssertFailedException("An inconsistent elapsed clock must fail before initialization."), token)).ConfigureAwait(false);
                Assert.Contains("elapsed game clock of its predecessor", clockError.Message);

                int rootHeaderLength;
                using (FileStream baseline = File.OpenRead(root.BaselinePath))
                {
                    await RecoveryBaselineHeaderCodec.SkipAsync(baseline, token).ConfigureAwait(false);
                    rootHeaderLength = checked((int)baseline.Position);
                }
                byte[] currentRoot = await File.ReadAllBytesAsync(root.BaselinePath, token).ConfigureAwait(false);
                Assert.AreEqual((byte)21, currentRoot[rootHeaderLength]);
                byte[] legacyRoot = new byte[currentRoot.Length - rootOccupationBytes - originalClock.Length - emptySignalCheckpointBytes - dieselStateBytes - authoredActivityDigestBytes - weatherBytes - slipperyTrackCapabilityBytes];
                int legacyDigestOffset = legacyRoot.Length - SHA256.HashSizeInBytes;
                currentRoot.AsSpan(0, legacyDigestOffset).CopyTo(legacyRoot);
                legacyRoot[rootHeaderLength] = 10;
                SHA256.HashData(legacyRoot.AsSpan(rootHeaderLength, legacyDigestOffset - rootHeaderLength), legacyRoot.AsSpan(legacyDigestOffset));
                string legacyPath = Path.Combine(directory.FullName, "legacy.baseline");
                await File.WriteAllBytesAsync(legacyPath, legacyRoot, token).ConfigureAwait(false);
                Simulation legacyReplay = await CommandLog.ReplayCommandJournalToMarkerAsync([(root.JournalPath, legacyPath)], beforeTest,
                    (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(legacyReplay, token).ConfigureAwait(false);
                Assert.AreEqual(EndOfTrainState.Disarmed, legacyReplay.OriginalPlayerTrain.EndOfTrainDevice.State);
                InvalidDataException missingSeed = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandLog.ReplayCommandJournalToMarkerAsync(
                    [(root.JournalPath, legacyPath)], comm.Marker, (_, _) => throw new AssertFailedException("EOT input without a seed must fail before initialization."), token)).ConfigureAwait(false);
                Assert.Contains("require a retained game clock", missingSeed.Message);

                void Request(EndOfTrainControl control) => live.Log.RequestEndOfTrainControl(control, static () => { });

                (Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) Capture()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return (marker, live.GameTime, device.State, device.EOTEmergencyBrakingOn, device.BrakeSystem.AngleCockBOpen,
                        device.BrakeSystem.BrakeLine1PressurePSI);
                }

                async Task AssertMarkerAsync((Guid Marker, double GameTime, EndOfTrainState State, bool Latch, bool Cock, float Pressure) expected, int start)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, tip], expected.Marker, sessionId, start,
                        (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    EndOfTrainDevice actual = replay.OriginalPlayerTrain.EndOfTrainDevice;
                    Assert.AreEqual(expected.GameTime, replay.GameTime);
                    Assert.AreEqual(expected.State, actual.State);
                    Assert.AreEqual(expected.Latch, actual.EOTEmergencyBrakingOn);
                    Assert.AreEqual(expected.Cock, actual.BrakeSystem.AngleCockBOpen);
                    Assert.AreEqual(expected.Pressure, actual.BrakeSystem.BrakeLine1PressurePSI, 0.001f);
                    Assert.AreEqual(displayId, actual.ID);
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        private static async Task<int> JournalOccupationPayloadSizeAsync(Simulation simulator)
        {
            // The wire size depends on the number of rows, not their unmanaged direction values.
            return MemoryPackSerializer.Serialize(await JournalOccupationPayloadShapeAsync(simulator).ConfigureAwait(false)).Length;
        }

        private static async Task<ImmutableArray<ImmutableArray<Direction>>> JournalOccupationPayloadShapeAsync(Simulation simulator)
            => (await simulator.SignalEnvironment.Snapshot().ConfigureAwait(false)).TrackCircuitSections.Select(section => new Direction[section.TrackCircuitState.OccupationStates.Length].ToImmutableArray()).ToImmutableArray();

        [TestMethod]
        public async Task LongEndOfTrainStockPathRoundTripsWithoutStoppingRecordingAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(LongEndOfTrainStockPathRoundTripsWithoutStoppingRecordingAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateEndOfTrainExploreAsync(directory.FullName, new string('E', 150), token).ConfigureAwait(false);
                (string journalPath, string baselinePath) = RetainedPair(directory.FullName, "root");
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, static () => { });
                Assert.AreEqual(EndOfTrainState.CommTestOn, live.OriginalPlayerTrain.EndOfTrainDevice.State);
                Assert.IsTrue(recording.RecordingActive);
                Guid marker = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([(journalPath, baselinePath)], marker, (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                Assert.AreEqual(EndOfTrainState.CommTestOn, replay.OriginalPlayerTrain.EndOfTrainDevice.State);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("", false)]
        public async Task FittedEndOfTrainControlsReplayNativeArmingAndEmergencyStatesAsync(string contentRoot, bool playback)
        {
            if (!NativeTestIsolation.IsWorkerProcess)
            {
                DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
                try
                {
                    // TrainCar binds to the first simulator in the process. Give each side its own clock.
                    string method = nameof(FittedEndOfTrainControlsReplayNativeArmingAndEmergencyStatesAsync);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, false], TestContext).ConfigureAwait(false);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, true], TestContext).ConfigureAwait(false);
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
                return;
            }

            CancellationToken token = TestContext.CancellationToken;
            string path = Path.Combine(contentRoot, "eot" + FileNameExtensions.ReplayFile);
            if (!playback)
            {
                Simulation live = await CreateEndOfTrainExploreAsync(contentRoot, token).ConfigureAwait(false);
                CommandLog log = live.Log;
                EndOfTrainDevice eot = live.OriginalPlayerTrain.EndOfTrainDevice;
                _ = log.CaptureReplaySave(Path.Combine(contentRoot, "checkpoint" + FileNameExtensions.ReplayFile), live.ClockTime);
                live.Update(0.25);

                live.OriginalPlayerTrain.EndOfTrainDevice = null;
                log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, RejectTakeover);
                live.OriginalPlayerTrain.EndOfTrainDevice = eot;
                log.RequestEndOfTrainControl(EndOfTrainControl.Disarm, RejectTakeover);
                log.RequestEndOfTrainControl(EndOfTrainControl.ArmTwoWay, RejectTakeover);
                log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, RejectTakeover);
                Assert.AreEqual(EndOfTrainState.Disarmed, eot.State);
                Assert.IsFalse(eot.EOTEmergencyBrakingOn);
                RequestAcceptedControl(EndOfTrainControl.CommTest, EndOfTrainState.Disarmed, false);
                log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, RejectTakeover);
                Assert.AreEqual(EndOfTrainState.CommTestOn, eot.State);
                AdvanceEndOfTrainClock(live, eot.CommTestDelayS, 0.25);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, eot.State);
                AdvanceEndOfTrainClock(live, eot.LocalTestDelayS - 0.25, 0.25);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, eot.State);
                log.RequestEndOfTrainControl(EndOfTrainControl.ArmTwoWay, RejectTakeover);
                live.Update(0.25);
                Assert.AreEqual(EndOfTrainState.ArmNow, eot.State);
                RequestAcceptedControl(EndOfTrainControl.ArmTwoWay, EndOfTrainState.ArmNow, false);
                RequestAcceptedControl(EndOfTrainControl.EmergencyBrake, EndOfTrainState.ArmedTwoWay, false);
                Assert.AreEqual(EndOfTrainState.ArmedTwoWay, eot.State);
                Assert.IsTrue(eot.EOTEmergencyBrakingOn);
                live.Update(0.25);
                Assert.IsTrue(eot.BrakeSystem.AngleCockBOpen);
                live.Update(0.25);
                RequestAcceptedControl(EndOfTrainControl.EmergencyBrake, EndOfTrainState.ArmedTwoWay, true);
                Assert.IsFalse(eot.EOTEmergencyBrakingOn);
                live.Update(0.25);
                Assert.IsFalse(eot.BrakeSystem.AngleCockBOpen);
                RequestAcceptedControl(EndOfTrainControl.Disarm, EndOfTrainState.ArmedTwoWay, false);
                Assert.AreEqual(EndOfTrainState.Disarmed, eot.State);
                await log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);

                void RequestAcceptedControl(EndOfTrainControl control, EndOfTrainState previousState, bool previousEmergency)
                {
                    int takeoverCount = 0;
                    log.RequestEndOfTrainControl(control, () =>
                    {
                        takeoverCount++;
                        Assert.AreEqual(previousState, eot.State);
                        Assert.AreEqual(previousEmergency, eot.EOTEmergencyBrakingOn);
                    });
                    Assert.AreEqual(1, takeoverCount);
                }
            }
            else
            {
                Simulation replay = await CreateEndOfTrainExploreAsync(contentRoot, token).ConfigureAwait(false);
                EndOfTrainDevice replayEot = replay.OriginalPlayerTrain.EndOfTrainDevice;
                double endpoint = replay.ClockTime + replayEot.CommTestDelayS + replayEot.LocalTestDelayS + 1;
                // Native disarm leaves the latch set. The recorded emergency request must set it, not toggle it.
                replayEot.InitializeLevel();
                replay.Log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, static () => { });
                replay.Log.RequestEndOfTrainControl(EndOfTrainControl.Disarm, static () => { });
                Assert.AreEqual(EndOfTrainState.Disarmed, replayEot.State);
                Assert.IsTrue(replayEot.EOTEmergencyBrakingOn);
                await replay.Log.LoadReplayHistoryAsync(path, endpoint, token).ConfigureAwait(false);
                EndOfTrainControlRequest[] requests = replay.Log.ReplayHistory.OfType<ReplayEntry<EndOfTrainControlRequest>>().Select(entry => entry.Payload).ToArray();
                Assert.AreSequenceEqual(
                    new (EndOfTrainControl, bool?)[]
                    {
                        (EndOfTrainControl.CommTest, null), (EndOfTrainControl.ArmTwoWay, null),
                        (EndOfTrainControl.EmergencyBrake, true), (EndOfTrainControl.EmergencyBrake, false), (EndOfTrainControl.Disarm, null),
                    }, requests.Select(request => (request.Control, request.EmergencyEnabled)).ToArray());
                Assert.IsTrue(requests.All(request => request.CarIndex == 1 && request.CarId == replayEot.CarID && request.StockPath == "REPLAYEOT/REPLAYEOT.EOT"));
                Assert.AreEqual(-1, replay.Log.FindReplayCheckpoint(_ => true));
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Log.PrepareManualReplay(1));
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);
                replay.Log.RequestEndOfTrainControl(EndOfTrainControl.EmergencyBrake, RejectTakeover);
                Assert.IsTrue(replay.Log.ReplayOwnsInput);
                replay.Update(0.25);
                Assert.AreEqual(EndOfTrainState.CommTestOn, replayEot.State);
                // This cadence first observes comm expiry late (5.25s instead of 5s).
                AdvanceEndOfTrainClock(replay, replayEot.CommTestDelayS + replayEot.LocalTestDelayS - 0.25, 0.75);
                Assert.AreEqual(EndOfTrainState.LocalTestOn, replayEot.State);
                replay.Update(0.25);
                Assert.AreEqual(EndOfTrainState.ArmedTwoWay, replayEot.State);
                Assert.IsTrue(replayEot.EOTEmergencyBrakingOn);
                replay.Update(0.25);
                Assert.IsTrue(replayEot.BrakeSystem.AngleCockBOpen);
                replay.Update(0.25);
                Assert.IsFalse(replayEot.EOTEmergencyBrakingOn);
                Assert.AreEqual(ReplayPlaybackState.Complete, replay.Update(0.25).Status);
                Assert.AreEqual(EndOfTrainState.Disarmed, replayEot.State);
                Assert.IsFalse(replayEot.BrakeSystem.AngleCockBOpen);

                await replay.Log.LoadReplayHistoryAsync(path, endpoint, token).ConfigureAwait(false);
                replay.Log.NoteSnapshotResume();
                Assert.ThrowsExactly<NotSupportedException>(() => replay.Log.CaptureReplaySave(path, replay.ClockTime));
            }

            static void RejectTakeover() => Assert.Fail("An absent device or rejected control must not take over replay.");
        }

        [TestMethod]
        [DataRow("missing")]
        [DataRow("position")]
        [DataRow("state")]
        public async Task FittedEndOfTrainReplayRejectsReceiverAndArmingMismatchesAsync(string mismatch)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(FittedEndOfTrainReplayRejectsReceiverAndArmingMismatchesAsync), [mismatch], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "eot-mismatch" + FileNameExtensions.ReplayFile);
                Simulation live = await CreateEndOfTrainExploreAsync(directory.FullName, token).ConfigureAwait(false);
                live.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, static () => { });
                await live.Log.CaptureReplaySave(path, live.ClockTime).PublishAsync(token).ConfigureAwait(false);

                Simulation replay = await CreateEndOfTrainExploreAsync(directory.FullName, token).ConfigureAwait(false);
                EndOfTrainDevice eot = replay.OriginalPlayerTrain.EndOfTrainDevice;
                await replay.Log.LoadReplayHistoryAsync(path, live.ClockTime, token).ConfigureAwait(false);
                replay.Log.PrepareManualReplay(0);
                replay.Log.BeginReplay(false, 0);
                switch (mismatch)
                {
                    case "missing": replay.OriginalPlayerTrain.EndOfTrainDevice = null; break;
                    case "position": replay.OriginalPlayerTrain.Cars.Reverse(); break;
                    case "state": eot.State = EndOfTrainState.ArmedTwoWay; break;
                }
                EndOfTrainState state = eot.State;
                Assert.ThrowsExactly<InvalidDataException>(() => replay.Update(0));
                Assert.AreEqual(ReplayPlaybackState.Failed, replay.Log.Status);
                Assert.AreEqual(state, eot.State);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task FittedEndOfTrainControlsStillWorkAfterResumeWithoutPublishingAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(FittedEndOfTrainControlsStillWorkAfterResumeWithoutPublishingAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
            try
            {
                Simulation simulator = await CreateEndOfTrainExploreAsync(directory.FullName, TestContext.CancellationToken).ConfigureAwait(false);
                simulator.Log.NoteSnapshotResume();
                simulator.Log.RequestEndOfTrainControl(EndOfTrainControl.CommTest, static () => { });
                Assert.AreEqual(EndOfTrainState.CommTestOn, simulator.OriginalPlayerTrain.EndOfTrainDevice.State);
                Assert.IsEmpty(simulator.Log.ReplayHistory.OfType<ReplayEntry<EndOfTrainControlRequest>>());
                Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave(Path.Combine(directory.FullName, "resumed" + FileNameExtensions.ReplayFile), simulator.ClockTime));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("", false)]
        public async Task EndOfTrainRemovalAndMountReplayAgainstTheOriginalConsistAsync(string contentRoot, bool playback)
        {
            if (!NativeTestIsolation.IsWorkerProcess)
            {
                DirectoryInfo directory = CreateEndOfTrainReplayDirectory();
                try
                {
                    string method = nameof(EndOfTrainRemovalAndMountReplayAgainstTheOriginalConsistAsync);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, false], TestContext).ConfigureAwait(false);
                    await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), method, [directory.FullName, true], TestContext).ConfigureAwait(false);
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
                return;
            }

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateEndOfTrainExploreAsync(contentRoot, token).ConfigureAwait(false);
            string replayPath = Path.Combine(contentRoot, "mount" + FileNameExtensions.ReplayFile);
            EndOfTrainDevice initial = simulator.OriginalPlayerTrain.EndOfTrainDevice;
            int carCount = simulator.OriginalPlayerTrain.Cars.Count;
            if (!playback)
            {
                Assert.IsFalse(simulator.Log.RequestEndOfTrainMount(true, initial.WagFilePath));
                Assert.IsFalse(simulator.Log.RequestEndOfTrainMount(false, Path.ChangeExtension(initial.WagFilePath, ".other")));
                Assert.IsEmpty(simulator.Log.ReplayHistory);
                Assert.IsTrue(simulator.Log.RequestEndOfTrainMount(false, initial.WagFilePath));
                Assert.IsNull(initial.Train);
                Assert.HasCount(carCount - 1, simulator.OriginalPlayerTrain.Cars);
                Assert.IsTrue(simulator.Log.RequestEndOfTrainMount(true, initial.WagFilePath));
                await simulator.Log.CaptureReplaySave(replayPath, simulator.ClockTime).PublishAsync(token).ConfigureAwait(false);
            }
            else
            {
                await simulator.Log.LoadReplayHistoryAsync(replayPath, simulator.ClockTime, token).ConfigureAwait(false);
                EndOfTrainMountRequest[] requests = simulator.Log.ReplayHistory.OfType<ReplayEntry<EndOfTrainMountRequest>>().Select(entry => entry.Payload).ToArray();
                Assert.HasCount(2, requests);
                Assert.IsFalse(requests[0].Mount);
                Assert.IsTrue(requests[1].Mount);
                simulator.Log.PrepareManualReplay(0);
                simulator.Log.BeginReplay(false, 0);
                simulator.Update(0);
                Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status);
                Assert.IsNull(initial.Train);
            }

            EndOfTrainDevice fitted = simulator.OriginalPlayerTrain.EndOfTrainDevice;
            Assert.AreNotSame(initial, fitted);
            Assert.AreSame(fitted, simulator.OriginalPlayerTrain.Cars[^1]);
            Assert.HasCount(carCount, simulator.OriginalPlayerTrain.Cars);
            Assert.AreEqual(EndOfTrainState.Disarmed, fitted.State);
        }

        private static DirectoryInfo CreateEndOfTrainReplayDirectory() => Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "eot-replay-" + Guid.NewGuid().ToString("N")));

        private static void AdvanceEndOfTrainClock(Simulation simulator, double seconds, double step)
        {
            for (double elapsed = 0; elapsed < seconds; elapsed += step)
                simulator.Update(Math.Min(step, seconds - elapsed));
        }

        private Task<Simulation> CreateEndOfTrainExploreAsync(string contentRoot, CancellationToken token) => CreateEndOfTrainExploreAsync(contentRoot, "ReplayEot", token);

        private async Task<Simulation> CreateEndOfTrainExploreAsync(string contentRoot, string stockName, CancellationToken token)
        {
            SyntheticPathFixture fixture = new(TestContext, contentRoot);
            string eotFolder = Path.Combine(fixture.ContentRoot, "Trains", "Orts_Eot", stockName);
            Directory.CreateDirectory(eotFolder);
            await File.WriteAllTextAsync(Path.Combine(eotFolder, stockName + ".eot"), """
                SIMISA@@@@@@@@@@JINX0D0t______
                Wagon ( ReplayEot
                    Type ( Freight )
                    Size ( 1m 1m 1m )
                    Mass ( 1t )
                    WheelRadius ( 0.3m )
                    NumWheels ( 2 )
                    BrakeSystemType ( Air_single_pipe )
                )
                ORTSEOT ( Level ( TwoWay ) )
                """, token).ConfigureAwait(false);
            string consist = await File.ReadAllTextAsync(fixture.ConsistFile, token).ConfigureAwait(false);
            await File.WriteAllTextAsync(fixture.ConsistFile, consist.Replace("EngineData ( BridgeEngine BridgeEngine ) )", $"""
                EngineData ( BridgeEngine BridgeEngine ) )
                ORTSEOT ( UiD ( 1 ) EOTData ( {stockName} {stockName} ) )
                """, StringComparison.Ordinal), token).ConfigureAwait(false);

            Simulation simulator = await fixture.CreateSimulator(false, token).ConfigureAwait(false);
            PathModel path = await fixture.GenerateSelectedPath(4, token).ConfigureAwait(false);
            simulator.SetExplore(path, fixture.ConsistFile, TimeSpan.FromHours(12), SeasonType.Summer, WeatherType.Clear);
            simulator.Start(token);
            simulator.GamePaused = false;
            Assert.IsNotNull(simulator.OriginalPlayerTrain.EndOfTrainDevice);
            return simulator;
        }
    }
}