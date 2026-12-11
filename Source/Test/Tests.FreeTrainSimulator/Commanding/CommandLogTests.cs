using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Orts.Simulation.Activities;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Logging;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Brakes.MSTS;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ReplayHeaderFixture
    {
        /// <summary>Gets the required app version in the on-disk header.</summary>
        public string MinimumReaderVersion { get; init; }

        /// <summary>Gets the number of frames in the file.</summary>
        public int EntryCount { get; init; }

        public ReplayHeaderFixture(string minimumReaderVersion, int entryCount)
        {
            MinimumReaderVersion = minimumReaderVersion;
            EntryCount = entryCount;
        }
    }

    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class CommandLogTests
    {
        [TestMethod]
        public async Task DiscardedManualHistoryCannotPublishSuffixButPreservesQueuedReplayAndFrozenSaveAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-reset-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string earlierPath = Path.Combine(directory.FullName, "earlier.replay");
                string laterPath = Path.Combine(directory.FullName, "later.replay");
                CommandLog log = CreateLog();
                log.RecordAppliedTrainBrakeValue(0.25f);
                PendingReplaySave frozen = log.CaptureReplaySave(earlierPath, 100);
                ReplaySaveMarker queued = new ReplaySaveMarker(101, "queued");
                log.Simulator.ReplayCommandList.Add(queued);
                log.BeginReplay(false, 0);

                log.DiscardManualReplayHistory();

                Assert.IsEmpty(log.CommandList);
                Assert.IsTrue(log.ReplayActive);
                Assert.HasCount(1, log.Simulator.ReplayCommandList);
                Assert.AreSame(queued, log.Simulator.ReplayCommandList[0]);
                Assert.AreEqual(ReplayPlaybackState.Complete, Schedule(log, 1, ReplayWaitMode.Accelerated).Status);
                log.RecordAppliedTrainBrakeValue(0.75f);
                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(laterPath, 101));
                Assert.IsFalse(File.Exists(laterPath));

                await frozen.PublishAsync(token).ConfigureAwait(false);
                CommandLog loaded = new CommandLog(null);
                await loaded.LoadLogAsync(earlierPath, 100, token).ConfigureAwait(false);
                Assert.HasCount(2, loaded.CommandList);
                Assert.AreEqual(0.25f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(loaded.CommandList[0]).Payload.Value);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ReplayFilePreservesTheCapturedPrefixAndRecordingOrder()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                log.RecordAppliedTrainBrakeValue(0.35f);
                log.CommandList.Add(new ReplaySaveMarker(99, "previous"));
                log.RecordCompletedTrainBrakeAdjustment(false, 0.1f, 97);
                log.RecordAppliedTrainBrakeValue(0.5f);
                PendingReplaySave pending = log.CaptureReplaySave(path, 100);
                log.Simulator.ClockTime++;
                log.RecordAppliedTrainBrakeValue(0.75f);

                await pending.PublishAsync(CancellationToken.None).ConfigureAwait(false);
                CommandLog loaded = new CommandLog(null);
                await loaded.LoadLogAsync(path, 100, CancellationToken.None).ConfigureAwait(false);

                Assert.HasCount(5, loaded.CommandList);
                Assert.AreEqual(0.35f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(loaded.CommandList[0]).Payload.Value);
                Assert.AreEqual("previous", Assert.IsInstanceOfType<ReplaySaveMarker>(loaded.CommandList[1]).FileStem);
                ReplayEntry<TrainBrakeAdjustment> hold = Assert.IsInstanceOfType<ReplayEntry<TrainBrakeAdjustment>>(loaded.CommandList[2]);
                Assert.AreEqual(97d, hold.ClockTime);
                Assert.IsFalse(hold.Payload.Increase);
                Assert.AreEqual(0.1f, hold.Payload.Target);
                Assert.AreEqual(0.5f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(loaded.CommandList[3]).Payload.Value);
                Assert.AreEqual("current", Assert.IsInstanceOfType<ReplaySaveMarker>(loaded.CommandList[4]).FileStem);
                Assert.AreEqual(0.75f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(log.CommandList[^1]).Payload.Value);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => loaded.LoadLogAsync(path, 101, CancellationToken.None)).ConfigureAwait(false);
                Assert.AreSame(hold, loaded.CommandList[2]);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ReexportedSavePackImportsMatchingReplayWithoutStaleCompanionsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string savePath = Path.Combine(directory.FullName, "snapshot.save");
                string replayPath = Path.ChangeExtension(savePath, ".replay");
                string reportPath = Path.ChangeExtension(savePath, ".txt");
                string packPath = Path.ChangeExtension(savePath, ".ORSavePack");
                GameSaveState snapshot = new GameSaveState { SimulatorSaveState = new SimulatorSaveState { ClockTime = 100 } };
                await GameSaveState.ToFile(savePath, snapshot, token).ConfigureAwait(false);
                CommandLog log = CreateLog();
                log.RecordAppliedTrainBrakeValue(0.35f);
                await log.CaptureReplaySave(replayPath, 100).PublishAsync(token).ConfigureAwait(false);
                byte[] report = new byte[16_384];
#pragma warning disable CA5394 // Do not use insecure randomness
                new Random(0).NextBytes(report);
#pragma warning restore CA5394 // Do not use insecure randomness
                await File.WriteAllBytesAsync(reportPath, report, token).ConfigureAwait(false);
                SavePackFile.Export(packPath, savePath);
                long originalPackLength = new FileInfo(packPath).Length;
                File.Delete(reportPath);

                SavePackFile.Export(packPath, savePath);
                Assert.IsLessThan(originalPackLength, new FileInfo(packPath).Length);
                byte[] saveBytes = await File.ReadAllBytesAsync(savePath, token).ConfigureAwait(false);
                byte[] replayBytes = await File.ReadAllBytesAsync(replayPath, token).ConfigureAwait(false);
                File.Delete(savePath);
                File.Delete(replayPath);
                SavePackFile.Import(packPath, directory.FullName);

                Assert.HasCount(3, directory.GetFiles());
                Assert.AreSequenceEqual(saveBytes, await File.ReadAllBytesAsync(savePath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(replayBytes, await File.ReadAllBytesAsync(replayPath, token).ConfigureAwait(false));
                GameSaveState imported = await GameSaveState.FromFile<GameSaveState>(savePath, token).ConfigureAwait(false);
                Assert.IsTrue(imported.Valid);
                Assert.AreEqual(100d, imported.SimulatorSaveState.ClockTime);
                CommandLog replay = new CommandLog(null);
                await replay.LoadLogAsync(replayPath, imported.SimulatorSaveState.ClockTime, token).ConfigureAwait(false);
                Assert.AreEqual(0.35f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(replay.CommandList[0]).Payload.Value);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void FailedSavePackExportKeepsExistingPackAndRemovesTemporaryFile()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-");
            try
            {
                string savePath = Path.Combine(directory.FullName, "snapshot.save");
                string packPath = Path.ChangeExtension(savePath, ".ORSavePack");
                File.WriteAllBytes(savePath, [1, 2, 3]);
                SavePackFile.Export(packPath, savePath);
                byte[] original = File.ReadAllBytes(packPath);
                File.Delete(savePath);

                Assert.ThrowsExactly<FileNotFoundException>(() => SavePackFile.Export(packPath, savePath));

                Assert.AreSequenceEqual(original, File.ReadAllBytes(packPath));
                Assert.HasCount(1, directory.GetFiles());
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PreCanceledReplayIoPreservesPublishedFileAndCurrentHistory()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                await log.CaptureReplaySave(path, 100).PublishAsync(CancellationToken.None).ConfigureAwait(false);
                byte[] original = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                log.RecordAppliedTrainBrakeValue(0.75f);
                PendingReplaySave pending = log.CaptureReplaySave(path, 100);
                Collection<IReplayEntry> history = log.CommandList;
                CancellationToken canceled = new CancellationToken(canceled: true);

                await Assert.ThrowsAsync<OperationCanceledException>(() => pending.PublishAsync(canceled)).ConfigureAwait(false);
                Assert.AreSequenceEqual(original, await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false));
                Assert.HasCount(1, directory.GetFiles());

                await Assert.ThrowsAsync<OperationCanceledException>(() => log.LoadLogAsync(path, 100, canceled)).ConfigureAwait(false);
                Assert.AreSame(history, log.CommandList);
                Assert.AreEqual(0.75f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(log.CommandList[1]).Payload.Value);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task FailedReplayReplacementPreservesDestinationAndCleansUpTemporaryFile()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                await log.CaptureReplaySave(path, 100).PublishAsync(CancellationToken.None).ConfigureAwait(false);
                byte[] original = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                log.RecordAppliedTrainBrakeValue(0.75f);
                PendingReplaySave pending = log.CaptureReplaySave(path, 100);

                using (FileStream destination = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => pending.PublishAsync(CancellationToken.None)).ConfigureAwait(false);
                }

                Assert.AreSequenceEqual(original, await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false));
                Assert.HasCount(1, directory.GetFiles());
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ManualHistoryOverflowDisablesNewCompanionsWithoutStoppingPlaybackAsync(bool overflowDuringReplay)
        {
            const int entryLimit = 1_000_000;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                await log.CaptureReplaySave(path, 100).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                byte[] original = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                IReplayEntry filler = new ReplayEntry<TrainBrakeValue>(100, new TrainBrakeValue(0.1f));
                while (log.CommandList.Count < entryLimit - 1)
                    log.CommandList.Add(filler);
                log.RecordAppliedTrainBrakeValue(0.25f);
                Assert.HasCount(entryLimit, log.CommandList);
                Assert.ThrowsExactly<InvalidDataException>(() => log.CaptureReplaySave(path, 100));

                if (!overflowDuringReplay)
                    log.RecordAppliedTrainBrakeValue(0.5f);
                TestControlCommand replayed = new TestControlCommand(100);
                log.Simulator.ReplayCommandList.Add(replayed);
                log.BeginReplay(false, 0);
                Assert.AreEqual(ReplayPlaybackState.Complete, Schedule(log, 0, ReplayWaitMode.Accelerated).Status);
                Assert.AreEqual(1, replayed.Executions);
                Assert.IsEmpty(log.CommandList);

                log.RecordAppliedTrainBrakeValue(0.75f);
                Assert.IsEmpty(log.CommandList);
                NotSupportedException overflow = Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, 100));
                Assert.AreEqual("The session exceeded the manual replay history limit.", overflow.Message);
                log.DiscardManualReplayHistory();
                log.MarkReplayHistoryUnavailable();
                log.RecordAppliedTrainBrakeValue(0.8f);
                Assert.IsEmpty(log.CommandList);
                Assert.AreEqual(overflow.Message, Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, 100)).Message);
                Assert.AreSequenceEqual(original, await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false));

                await log.LoadLogAsync(path, 100, TestContext.CancellationToken).ConfigureAwait(false);
                log.RecordAppliedTrainBrakeValue(0.9f);
                Assert.HasCount(2, log.CommandList);
                Assert.IsNotNull(log.CaptureReplaySave(path, 100));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void ExternalAlerterRejectsUnflaggedHistoryWithoutInitialCabOccupancy()
        {
            CommandLog log = CreateLog();
            typeof(Simulation).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(log.Simulator, new ProfileUserSettingsModel { Alerter = true, AlerterExternal = true });
            log.CommandList.Add(new ReplaySaveMarker(102, "terminal"));

            Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(0));
            Assert.HasCount(1, log.CommandList);
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void ManualReplayCheckpointSkipsSnapshotInsideBackdatedCameraGesture()
        {
            CommandLog log = CreateLog();
            ReplaySaveMarker before = new ReplaySaveMarker(101, "before");
            ReplaySaveMarker inside = new ReplaySaveMarker(103, "inside");
            ReplaySaveMarker terminal = new ReplaySaveMarker(105, "terminal");
            log.CommandList.Add(before);
            log.CommandList.Add(inside);
            log.CommandList.Add(new ReplayEntry<CameraReplayRequest>(102, new CameraReplayRequest
            {
                Action = CameraReplayAction.TrackY,
                X = 1,
                Y = 0,
                Z = 0,
                Duration = 2,
            }));
            log.CommandList.Add(terminal);

            Assert.AreEqual(0, log.FindReplayCheckpoint(_ => true));
        }

        [TestMethod]
        public void ReplayFilePreservesTrackingCameraMotion()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-camera-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "tracking.replay");
                CommandLog log = CreateLog();
                log.CommandList.Add(new ReplayEntry<CameraReplayRequest>(96.5, new CameraReplayRequest
                {
                    Action = CameraReplayAction.TrackY,
                    X = 1.5f,
                    Y = 0,
                    Z = 0,
                    Duration = 3.5,
                }));

                log.CaptureReplaySave(path, 100).Publish();
                CommandLog loaded = new CommandLog(null);
                loaded.LoadLog(path, 100);

                Assert.HasCount(2, loaded.CommandList);
                ReplayEntry<CameraReplayRequest> replay = Assert.IsInstanceOfType<ReplayEntry<CameraReplayRequest>>(loaded.CommandList[0]);
                Assert.AreEqual(CameraReplayAction.TrackY, replay.Payload.Action);
                Assert.AreEqual(1.5f, replay.Payload.X);
                Assert.AreEqual(0f, replay.Payload.Y);
                Assert.AreEqual(0f, replay.Payload.Z);
                Assert.AreEqual(96.5, replay.ClockTime);
                Assert.AreEqual(3.5, replay.Payload.Duration);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false, true, true)]
        [DataRow(true, false, true)]
        [DataRow(true, true, false)]
        public void CameraHistoryIsOmittedOnlyWhenExternalAlerterCannotUseIt(bool alerter, bool alerterExternal, bool canPublish)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-camera-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                typeof(Simulation).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(log.Simulator, new ProfileUserSettingsModel { Alerter = alerter, AlerterExternal = alerterExternal });
                log.RecordCameraActivity();
                log.RecordCameraActivity();
                Assert.IsEmpty(log.CommandList);
                log.RecordAppliedTrainBrakeValue(0.35f);

                if (canPublish)
                {
                    log.CaptureReplaySave(path, 100).Publish();
                    Assert.HasCount(2, log.CommandList);
                    CommandLog loaded = new CommandLog(null);
                    loaded.LoadLog(path, 100);
                    Assert.HasCount(2, loaded.CommandList);
                    Assert.AreEqual(0.35f, Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(loaded.CommandList[0]).Payload.Value);
                    Assert.IsInstanceOfType<ReplaySaveMarker>(loaded.CommandList[1]);

                    log.LoadLog(path, 100);
                    log.PrepareManualReplay(0);
                    Assert.HasCount(2, log.Simulator.ReplayCommandList);
                    log.BeginReplay(false, 0);

                    CommandLog resumed = CreateLog();
                    typeof(Simulation).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(resumed.Simulator, log.Simulator.UserSettings);
                    resumed.LoadLog(path, 100);
                    string continuation = Path.Combine(directory.FullName, "continuation.replay");
                    resumed.CaptureReplaySave(continuation, 100).Publish();

                    log.Simulator.UserSettings.Alerter = true;
                    log.Simulator.UserSettings.AlerterExternal = true;
                    foreach (string restrictedPath in new[] { path, continuation })
                    {
                        resumed.LoadLog(restrictedPath, 100);
                        Assert.ThrowsExactly<InvalidDataException>(() => resumed.PrepareManualReplay(0));
                        Assert.ThrowsExactly<InvalidDataException>(() => resumed.BeginReplay(false, 0));
                        Assert.ThrowsExactly<InvalidDataException>(() => resumed.CaptureReplaySave(restrictedPath, 100));
                        Assert.IsEmpty(resumed.Simulator.ReplayCommandList);
                    }
                }
                else
                {
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, 100));
                    Assert.IsFalse(File.Exists(path));
                    Assert.HasCount(1, log.CommandList);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void LoadingUnrestrictedHistoryClearsLiveCameraActivity()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-camera-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "unrestricted.replay");
                CommandLog log = CreateLog();
                typeof(Simulation).GetField("<UserSettings>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(log.Simulator, new ProfileUserSettingsModel { Alerter = true, AlerterExternal = true });
                log.CaptureReplaySave(path, 100).Publish();
                log.RecordCameraActivity();
                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, 100));

                log.LoadLog(path, 100);

                Assert.IsNotNull(log.CaptureReplaySave(path, 100));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public void UnsupportedHistoryDoesNotReplaceAnExistingReplay()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                log.CaptureReplaySave(path, 100).Publish();
                byte[] original = File.ReadAllBytes(path);
                log.CommandList.Add(new TestControlCommand(100));

                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, 100));
                Assert.AreSequenceEqual(original, File.ReadAllBytes(path));
                Assert.HasCount(2, log.CommandList);
                Assert.HasCount(1, directory.GetFiles());

                log.MarkReplayHistoryUnavailable();
                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, 100));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("header length")]
        [DataRow("missing version")]
        [DataRow("invalid version")]
        [DataRow("future version")]
        [DataRow("count")]
        [DataRow("negative count overflow")]
        [DataRow("kind")]
        [DataRow("default headlight action")]
        [DataRow("default odometer edge")]
        [DataRow("missing bell value")]
        [DataRow("missing scoop value")]
        [DataRow("missing sander value")]
        [DataRow("missing exhauster value")]
        [DataRow("missing pantograph position")]
        [DataRow("invalid pantograph number")]
        [DataRow("pantograph number above maximum")]
        [DataRow("default brake equipment action")]
        [DataRow("unknown brake equipment action")]
        [DataRow("missing door side")]
        [DataRow("invalid door side")]
        [DataRow("missing door position")]
        [DataRow("missing steam valve position")]
        [DataRow("default steam valve")]
        [DataRow("missing steam firing position")]
        [DataRow("default steam firing control")]
        [DataRow("unknown steam firing control")]
        [DataRow("default steam fireman action")]
        [DataRow("unknown steam fireman action")]
        [DataRow("missing steam gear position")]
        [DataRow("unknown steam gear position")]
        [DataRow("unknown steam handle")]
        [DataRow("unknown steam handle action")]
        [DataRow("missing steam handle value")]
        [DataRow("nonfinite steam handle value")]
        [DataRow("unexpected steam handle percent")]
        [DataRow("steam handle percent below minimum")]
        [DataRow("steam handle percent above maximum")]
        [DataRow("cab scroll outside supported range")]
        [DataRow("trackside pan with unexpected axis")]
        [DataRow("trackside elevation outside supported range")]
        [DataRow("default traction device")]
        [DataRow("unknown traction action")]
        [DataRow("orphan traction release")]
        [DataRow("traction hold at save marker")]
        [DataRow("default player power action")]
        [DataRow("orphan player power release")]
        [DataRow("player power hold at save marker")]
        [DataRow("default brake button")]
        [DataRow("missing brake button state")]
        [DataRow("orphan brake button release")]
        [DataRow("brake button hold at save marker")]
        [DataRow("default throttle action")]
        [DataRow("missing throttle value")]
        [DataRow("nonfinite throttle value")]
        [DataRow("unexpected throttle value")]
        [DataRow("default brake handle")]
        [DataRow("unknown brake handle action")]
        [DataRow("missing brake handle value")]
        [DataRow("nonfinite brake handle value")]
        [DataRow("unexpected brake handle value")]
        [DataRow("unknown safety control")]
        [DataRow("missing safety control state")]
        [DataRow("alerter hold at save marker")]
        [DataRow("missing indexed TCS index")]
        [DataRow("negative indexed TCS index")]
        [DataRow("missing indexed TCS selector")]
        [DataRow("missing indexed TCS state")]
        [DataRow("indexed TCS hold at save marker")]
        [DataRow("invalid per-car selector")]
        [DataRow("invalid per-car slot")]
        [DataRow("invalid per-car stock path")]
        [DataRow("invalid junction route")]
        [DataRow("moving-table hold at save marker")]
        [DataRow("orphan moving-table release")]
        [DataRow("refill hold at save marker")]
        [DataRow("orphan refill release")]
        [DataRow("length")]
        [DataRow("truncated")]
        [DataRow("trailing")]
        public void InvalidReplayDoesNotReplaceLoadedHistory(string corruption)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                log.CaptureReplaySave(path, 100).Publish();
                IReplayEntry published = log.CommandList[0];
                byte[] bytes = File.ReadAllBytes(path);
                int headerLength = BinaryPrimitives.ReadInt32LittleEndian(bytes);
                int firstFrame = sizeof(int) + headerLength;
                ReplayHeaderFixture header = MemoryPackSerializer.Deserialize<ReplayHeaderFixture>(bytes.AsSpan(sizeof(int), headerLength));
                Assert.AreEqual(VersionInfo.Version, header.MinimumReaderVersion);
                Assert.AreEqual(1, header.EntryCount);
                switch (corruption)
                {
                    case "header length": bytes.AsSpan(0, sizeof(int)).Clear(); break;
                    case "missing version": bytes = ReplaceReplayHeader(bytes, firstFrame, null, 1); break;
                    case "invalid version": bytes = ReplaceReplayHeader(bytes, firstFrame, "not-an-app-version", 1); break;
                    case "future version": bytes = ReplaceReplayHeader(bytes, firstFrame, "999999.0.0", 1); break;
                    case "count": bytes = ReplaceReplayHeader(bytes, firstFrame, header.MinimumReaderVersion, int.MaxValue); break;
                    case "negative count overflow": bytes = ReplaceReplayHeader(bytes, firstFrame, header.MinimumReaderVersion, int.MinValue); break;
                    case "kind": bytes[firstFrame] = 255; break;
                    case "default headlight action":
                    case "default odometer edge":
                    case "missing bell value":
                    case "missing scoop value":
                    case "missing sander value":
                    case "missing exhauster value":
                    case "missing pantograph position":
                    case "invalid pantograph number":
                    case "pantograph number above maximum":
                    case "default brake equipment action":
                    case "unknown brake equipment action":
                    case "missing door side":
                    case "invalid door side":
                    case "missing door position":
                    case "missing steam valve position":
                    case "default steam valve":
                    case "missing steam firing position":
                    case "default steam firing control":
                    case "unknown steam firing control":
                    case "default steam fireman action":
                    case "unknown steam fireman action":
                    case "missing steam gear position":
                    case "unknown steam gear position":
                    case "unknown steam handle":
                    case "unknown steam handle action":
                    case "missing steam handle value":
                    case "nonfinite steam handle value":
                    case "unexpected steam handle percent":
                    case "steam handle percent below minimum":
                    case "steam handle percent above maximum":
                    case "cab scroll outside supported range":
                    case "trackside pan with unexpected axis":
                    case "trackside elevation outside supported range":
                    case "default traction device":
                    case "unknown traction action":
                    case "orphan traction release":
                    case "traction hold at save marker":
                    case "default player power action":
                    case "orphan player power release":
                    case "player power hold at save marker":
                    case "default brake button":
                    case "missing brake button state":
                    case "orphan brake button release":
                    case "brake button hold at save marker":
                    case "default throttle action":
                    case "missing throttle value":
                    case "nonfinite throttle value":
                    case "unexpected throttle value":
                    case "default brake handle":
                    case "unknown brake handle action":
                    case "missing brake handle value":
                    case "nonfinite brake handle value":
                    case "unexpected brake handle value":
                    case "unknown safety control":
                    case "missing safety control state":
                    case "alerter hold at save marker":
                    case "missing indexed TCS index":
                    case "negative indexed TCS index":
                    case "missing indexed TCS selector":
                    case "missing indexed TCS state":
                    case "indexed TCS hold at save marker":
                    case "invalid per-car selector":
                    case "invalid per-car slot":
                    case "invalid per-car stock path":
                    case "invalid junction route":
                    case "moving-table hold at save marker":
                    case "orphan moving-table release":
                    case "refill hold at save marker":
                    case "orphan refill release":
                        (byte kind, byte[] payload) = corruption switch
                        {
                            "unknown safety control" => SafetyControlFrame((SafetyControl)99, true),
                            "missing safety control state" => SafetyControlFrame(SafetyControl.EmergencyPushButton, null),
                            "alerter hold at save marker" => SafetyControlFrame(SafetyControl.Alerter, true),
                            "missing indexed TCS index" => TcsControlFrame(null, TcsControl.Switch, true),
                            "negative indexed TCS index" => TcsControlFrame(-1, TcsControl.Switch, true),
                            "missing indexed TCS selector" => TcsControlFrame(0, TcsControl.None, false),
                            "missing indexed TCS state" => TcsControlFrame(0, TcsControl.Switch, null),
                            "indexed TCS hold at save marker" => TcsControlFrame(0, TcsControl.MomentaryButton, true),
                            "invalid per-car selector" => CarOperationFrame(CarOperation.None, 1, "CAR/CAR.WAG"),
                            "invalid per-car slot" => CarOperationFrame(CarOperation.Handbrake, -1, "CAR/CAR.WAG"),
                            "invalid per-car stock path" => CarOperationFrame(CarOperation.Handbrake, 1, "../CAR.WAG"),
                            "invalid junction route" => ((byte)43, MemoryPackSerializer.Serialize(new ReplayEntry<JunctionSwitchRequest>(100,
                                new JunctionSwitchRequest { JunctionNodeIndex = 3, CircuitIndex = 2, TrainNumber = 0, ControlMode = TrainControlMode.Explorer,
                                    RelativeDirection = Direction.Forward, ReservationDirection = null, TargetRoute = 2 }))),
                            "moving-table hold at save marker" => MovingTableFrame(pressed: true),
                            "orphan moving-table release" => MovingTableFrame(pressed: false),
                            "refill hold at save marker" => RefillFrame(pressed: true),
                            "orphan refill release" => RefillFrame(pressed: false),
                            "default brake handle" => BrakeHandleFrame(BrakeHandle.None, BrakeHandleAction.StartIncrease, null),
                            "unknown brake handle action" => BrakeHandleFrame(BrakeHandle.Independent, (BrakeHandleAction)100, null),
                            "missing brake handle value" => BrakeHandleFrame(BrakeHandle.Brakeman, BrakeHandleAction.SetValue, null),
                            "nonfinite brake handle value" => BrakeHandleFrame(BrakeHandle.Dynamic, BrakeHandleAction.StartDecrease, float.PositiveInfinity),
                            "unexpected brake handle value" => BrakeHandleFrame(BrakeHandle.Dynamic, BrakeHandleAction.StopIncrease, 0),
                            "default throttle action" => ThrottleFrame(ThrottleReplayAction.None, null),
                            "missing throttle value" => ThrottleFrame(ThrottleReplayAction.SetValue, null),
                            "nonfinite throttle value" => ThrottleFrame(ThrottleReplayAction.SetValue, float.NaN),
                            "unexpected throttle value" => ThrottleFrame(ThrottleReplayAction.IncreasePressed, 0),
                            "default brake button" => CabButtonFrame(default, pressed: true),
                            "missing brake button state" => CabButtonFrame(CabButton.BailOff, pressed: null),
                            "orphan brake button release" => CabButtonFrame(CabButton.BailOff, pressed: false),
                            "brake button hold at save marker" => CabButtonFrame(CabButton.QuickRelease, pressed: true),
                            "default player power action" => PlayerPowerFrame(PlayerPowerAction.None),
                            "orphan player power release" => PlayerPowerFrame(PlayerPowerAction.ReleaseServiceRetention),
                            "player power hold at save marker" => PlayerPowerFrame(PlayerPowerAction.PressBatteryOpen),
                            "default traction device" => TractionFrame(TractionSwitchDevice.None, TractionSwitchAction.CloseOrder),
                            "unknown traction action" => TractionFrame(TractionSwitchDevice.CircuitBreaker, (TractionSwitchAction)99),
                            "orphan traction release" => TractionFrame(TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.ReleaseCloseButton),
                            "traction hold at save marker" => TractionFrame(TractionSwitchDevice.CircuitBreaker, TractionSwitchAction.PressCloseButton),
                            "cab scroll outside supported range" => ((byte)30, MemoryPackSerializer.Serialize(new ReplayEntry<CameraReplayRequest>(100, new CameraReplayRequest { Action = CameraReplayAction.Cab2DScroll, X = float.MaxValue, Y = 0, Z = 0, Duration = 0 }))),
                            "trackside pan with unexpected axis" => ((byte)30, MemoryPackSerializer.Serialize(new ReplayEntry<CameraReplayRequest>(100, new CameraReplayRequest { Action = CameraReplayAction.TracksidePan, X = 1, Y = 1, Z = 0, Duration = 0 }))),
                            "trackside elevation outside supported range" => ((byte)30, MemoryPackSerializer.Serialize(new ReplayEntry<CameraReplayRequest>(100, new CameraReplayRequest { Action = CameraReplayAction.TracksideElevation, X = float.MaxValue, Y = 0, Z = 0, Duration = 0 }))),
                            "default headlight action" => ((byte)15, MemoryPackSerializer.Serialize(new ReplayEntry<HeadlightRequest>(100, new HeadlightRequest { Action = default }))),
                            "default odometer edge" => ((byte)16, MemoryPackSerializer.Serialize(new ReplayEntry<OdometerResetRequest>(100, new OdometerResetRequest { Edge = default }))),
                            "missing bell value" => ((byte)17, MemoryPackSerializer.Serialize(new ReplayEntry<ManualBellRequest>(100, new ManualBellRequest { Enabled = null }))),
                            "missing scoop value" => ((byte)18, MemoryPackSerializer.Serialize(new ReplayEntry<WaterScoopRequest>(100, new WaterScoopRequest { Lowered = null }))),
                            "missing sander value" => ((byte)19, MemoryPackSerializer.Serialize(new ReplayEntry<SanderRequest>(100, new SanderRequest { Enabled = null }))),
                            "missing exhauster value" => ((byte)20, MemoryPackSerializer.Serialize(new ReplayEntry<VacuumExhausterRequest>(100, new VacuumExhausterRequest { Enabled = null }))),
                            "missing pantograph position" => ((byte)21, MemoryPackSerializer.Serialize(new ReplayEntry<PantographRequest>(100, new PantographRequest { Number = 1, Raised = null }))),
                            "invalid pantograph number" => ((byte)21, MemoryPackSerializer.Serialize(new ReplayEntry<PantographRequest>(100, new PantographRequest { Number = 0, Raised = false }))),
                            "pantograph number above maximum" => ((byte)21, MemoryPackSerializer.Serialize(new ReplayEntry<PantographRequest>(100, new PantographRequest { Number = 5, Raised = false }))),
                            "default brake equipment action" => ((byte)22, MemoryPackSerializer.Serialize(new ReplayEntry<TrainBrakeEquipmentRequest>(100, new TrainBrakeEquipmentRequest { Action = TrainBrakeEquipmentAction.None }))),
                            "unknown brake equipment action" => ((byte)22, MemoryPackSerializer.Serialize(new ReplayEntry<TrainBrakeEquipmentRequest>(100, new TrainBrakeEquipmentRequest { Action = (TrainBrakeEquipmentAction)99 }))),
                            "missing door side" => ((byte)23, MemoryPackSerializer.Serialize(new ReplayEntry<TrainDoorRequest>(100, new TrainDoorRequest { Side = null, Open = true }))),
                            "invalid door side" => ((byte)23, MemoryPackSerializer.Serialize(new ReplayEntry<TrainDoorRequest>(100, new TrainDoorRequest { Side = DoorSide.Both, Open = false }))),
                            "missing door position" => ((byte)23, MemoryPackSerializer.Serialize(new ReplayEntry<TrainDoorRequest>(100, new TrainDoorRequest { Side = DoorSide.Left, Open = null }))),
                            "missing steam valve position" => ((byte)25, MemoryPackSerializer.Serialize(new ReplayEntry<SteamValveRequest>(100, new SteamValveRequest { Valve = SteamValve.Blowdown, Open = null }))),
                            "default steam valve" => ((byte)25, MemoryPackSerializer.Serialize(new ReplayEntry<SteamValveRequest>(100, new SteamValveRequest { Valve = SteamValve.None, Open = false }))),
                            "missing steam firing position" => ((byte)26, MemoryPackSerializer.Serialize(new ReplayEntry<SteamFiringRequest>(100, new SteamFiringRequest { Control = SteamFiringControl.Injector1, Enabled = null }))),
                            "default steam firing control" => ((byte)26, MemoryPackSerializer.Serialize(new ReplayEntry<SteamFiringRequest>(100, new SteamFiringRequest { Control = SteamFiringControl.None, Enabled = false }))),
                            "unknown steam firing control" => ((byte)26, MemoryPackSerializer.Serialize(new ReplayEntry<SteamFiringRequest>(100, new SteamFiringRequest { Control = (SteamFiringControl)99, Enabled = false }))),
                            "default steam fireman action" => ((byte)27, MemoryPackSerializer.Serialize(new ReplayEntry<SteamFiremanRequest>(100, new SteamFiremanRequest { Action = SteamFiremanAction.None }))),
                            "unknown steam fireman action" => ((byte)27, MemoryPackSerializer.Serialize(new ReplayEntry<SteamFiremanRequest>(100, new SteamFiremanRequest { Action = (SteamFiremanAction)99 }))),
                            "missing steam gear position" => ((byte)28, MemoryPackSerializer.Serialize(new ReplayEntry<SteamGearRequest>(100, new SteamGearRequest { Position = null }))),
                            "unknown steam gear position" => ((byte)28, MemoryPackSerializer.Serialize(new ReplayEntry<SteamGearRequest>(100, new SteamGearRequest { Position = (SteamGearPosition)99 }))),
                            "unknown steam handle" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = (SteamHandleControl)99, Action = SteamHandleAction.Stop, Value = null }))),
                            "unknown steam handle action" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = SteamHandleControl.Cutoff, Action = (SteamHandleAction)99, Value = null }))),
                            "missing steam handle value" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = SteamHandleControl.Cutoff, Action = SteamHandleAction.SetValue, Value = null }))),
                            "nonfinite steam handle value" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = SteamHandleControl.Cutoff, Action = SteamHandleAction.SetValue, Value = float.NaN }))),
                            "unexpected steam handle percent" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = SteamHandleControl.FireboxDoor, Action = SteamHandleAction.SetPercent, Value = 50 }))),
                            "steam handle percent below minimum" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = SteamHandleControl.Cutoff, Action = SteamHandleAction.SetPercent, Value = -101 }))),
                            "steam handle percent above maximum" => ((byte)29, MemoryPackSerializer.Serialize(new ReplayEntry<SteamHandleRequest>(100, new SteamHandleRequest { Control = SteamHandleControl.Cutoff, Action = SteamHandleAction.SetPercent, Value = 101 }))),
                            _ => throw new InvalidOperationException(corruption),
                        };
                        const int prefixSize = sizeof(byte) + sizeof(int);
                        Array.Resize(ref bytes, bytes.Length + prefixSize + payload.Length);
                        Array.Copy(bytes, firstFrame, bytes, firstFrame + prefixSize + payload.Length, bytes.Length - firstFrame - prefixSize - payload.Length);
                        bytes[firstFrame] = kind;
                        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(firstFrame + sizeof(byte)), payload.Length);
                        payload.CopyTo(bytes.AsSpan(firstFrame + prefixSize));
                        bytes = ReplaceReplayHeader(bytes, firstFrame, header.MinimumReaderVersion, 2);
                        break;
                    case "length": bytes.AsSpan(firstFrame + sizeof(byte), sizeof(int)).Clear(); break;
                    case "truncated": Array.Resize(ref bytes, bytes.Length - 1); break;
                    case "trailing": Array.Resize(ref bytes, bytes.Length + 1); break;
                }
                File.WriteAllBytes(path, bytes);

                InvalidDataException failure = Assert.ThrowsExactly<InvalidDataException>(() => log.LoadLog(path, 100));
                if (corruption == "future version")
                    Assert.Contains("requires FreeTrainSimulator 999999.0.0 or newer", failure.Message);
                if (corruption.StartsWith("missing indexed TCS", StringComparison.Ordinal) || corruption == "negative indexed TCS index")
                    Assert.Contains("invalid indexed TCS request", failure.Message);
                if (corruption == "indexed TCS hold at save marker")
                    Assert.Contains("save marker during an indexed TCS button hold", failure.Message);
                if (corruption.StartsWith("invalid per-car", StringComparison.Ordinal))
                    Assert.Contains("invalid per-car operation request", failure.Message);
                if (corruption == "default headlight action")
                    Assert.Contains("invalid headlight request", failure.Message);
                if (corruption == "default odometer edge")
                    Assert.Contains("invalid odometer reset request", failure.Message);
                if (corruption == "missing bell value")
                    Assert.Contains("invalid manual bell request", failure.Message);
                if (corruption == "missing scoop value")
                    Assert.Contains("invalid water scoop request", failure.Message);
                if (corruption == "missing sander value")
                    Assert.Contains("invalid sander request", failure.Message);
                if (corruption == "missing exhauster value")
                    Assert.Contains("invalid vacuum exhauster request", failure.Message);
                if (corruption is "missing pantograph position" or "invalid pantograph number" or "pantograph number above maximum")
                    Assert.Contains("invalid pantograph request", failure.Message);
                if (corruption is "default brake equipment action" or "unknown brake equipment action")
                    Assert.Contains("invalid train brake equipment request", failure.Message);
                if (corruption is "missing door side" or "invalid door side" or "missing door position")
                    Assert.Contains("invalid train door request", failure.Message);
                if (corruption is "missing steam valve position" or "default steam valve")
                    Assert.Contains("invalid steam valve request", failure.Message);
                if (corruption is "default traction device" or "unknown traction action")
                    Assert.Contains("invalid traction-switch request", failure.Message);
                if (corruption == "orphan traction release")
                    Assert.Contains("unmatched traction-switch button edge", failure.Message);
                if (corruption == "traction hold at save marker")
                    Assert.Contains("save marker during a traction-switch button hold", failure.Message);
                if (corruption == "default player power action")
                    Assert.Contains("invalid player power request", failure.Message);
                if (corruption == "orphan player power release")
                    Assert.Contains("unmatched player power button edge", failure.Message);
                if (corruption == "player power hold at save marker")
                    Assert.Contains("save marker during a player power button hold", failure.Message);
                if (corruption is "default brake button" or "missing brake button state")
                    Assert.Contains("invalid cab button request", failure.Message);
                if (corruption == "orphan brake button release")
                    Assert.Contains("unmatched cab button edge", failure.Message);
                if (corruption == "brake button hold at save marker")
                    Assert.Contains("save marker during a cab button hold", failure.Message);
                if (corruption is "default throttle action" or "missing throttle value" or "nonfinite throttle value" or "unexpected throttle value")
                    Assert.Contains("invalid throttle request", failure.Message);
                if (corruption.Contains("brake handle", StringComparison.Ordinal))
                    Assert.Contains("invalid brake handle request", failure.Message);
                if (corruption is "unknown safety control" or "missing safety control state")
                    Assert.Contains("invalid safety control request", failure.Message);
                if (corruption == "alerter hold at save marker")
                    Assert.Contains("save marker during an alerter button hold", failure.Message);
                Assert.HasCount(1, log.CommandList);
                Assert.AreSame(published, log.CommandList[0]);
            }
            finally
            {
                directory.Delete(recursive: true);
            }

            static (byte, byte[]) TractionFrame(TractionSwitchDevice device, TractionSwitchAction action) =>
                (31, MemoryPackSerializer.Serialize(new ReplayEntry<TractionSwitchRequest>(100, new TractionSwitchRequest { Device = device, Action = action })));
            static (byte, byte[]) MovingTableFrame(bool pressed) =>
                (44, MemoryPackSerializer.Serialize(new ReplayEntry<MovingTableReplayRequest>(100, new MovingTableReplayRequest
                {
                    WorldFile = "w+000000+000000.w", Uid = 1, Kind = MovingTableReplayKind.Turntable, Pressed = pressed,
                    Clockwise = true, Pose = 0, ConnectedTrackEnd = -1, TrainNumber = null, ControlMode = null,
                    Seeking = pressed ? null : false, ForwardTarget = pressed ? null : -1, RearTarget = pressed ? null : -1,
                })));
            static (byte, byte[]) RefillFrame(bool pressed) =>
                (45, MemoryPackSerializer.Serialize(new ReplayEntry<RefillRequest>(100, new RefillRequest
                {
                    Pressed = pressed, TrainNumber = 0, PlayerIndex = 0, ConsistFingerprint = new string('A', 64),
                    Pickup = new RefillPickupRequest
                    {
                        TileX = 0, TileZ = 0, ObjectId = 1, Type = PickupType.FuelDiesel, IntakeCarIndex = 0, IntakeIndex = 0,
                        ControllerCarIndex = 0, FeedRate = 1, InitialFraction = 0.5f, StepSize = 0.1f, Maximum = 1,
                    },
                })));
            static (byte, byte[]) PlayerPowerFrame(PlayerPowerAction action) =>
                (32, MemoryPackSerializer.Serialize(new ReplayEntry<PlayerPowerRequest>(100, new PlayerPowerRequest { Action = action })));
            static (byte, byte[]) CabButtonFrame(CabButton button, bool? pressed) =>
                (33, MemoryPackSerializer.Serialize(new ReplayEntry<CabButtonRequest>(100, new CabButtonRequest { Button = button, Pressed = pressed })));
            static (byte, byte[]) ThrottleFrame(ThrottleReplayAction action, float? value) =>
                (34, MemoryPackSerializer.Serialize(new ReplayEntry<ThrottleReplayRequest>(100, new ThrottleReplayRequest { Action = action, Value = value })));
            static (byte, byte[]) BrakeHandleFrame(BrakeHandle handle, BrakeHandleAction action, float? value) =>
                (35, MemoryPackSerializer.Serialize(new ReplayEntry<BrakeHandleRequest>(100, new BrakeHandleRequest { Handle = handle, Action = action, Value = value })));
            static (byte, byte[]) CarOperationFrame(CarOperation operation, int index, string stockPath) =>
                (39, MemoryPackSerializer.Serialize(new ReplayEntry<CarOperationRequest>(100, new CarOperationRequest
                {
                    Operation = operation, CarIndex = index, StockPath = stockPath, CarId = "0 - 1", Enabled = true, Flipped = false,
                })));
            static (byte, byte[]) TcsControlFrame(int? index, TcsControl control, bool? enabled) =>
                (37, MemoryPackSerializer.Serialize(new ReplayEntry<TcsControlRequest>(100, new TcsControlRequest { Index = index, Control = control, Enabled = enabled })));

            static (byte, byte[]) SafetyControlFrame(SafetyControl control, bool? pressed) =>
                (36, MemoryPackSerializer.Serialize(new ReplayEntry<SafetyControlRequest>(100, new SafetyControlRequest { Control = control, Pressed = pressed })));
        }

        [TestMethod]
        public void HeadlightRejectsNoneBeforeResolvingALocomotive()
        {
            CommandLog log = new CommandLog(null);
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => log.ChangeHeadlight(HeadlightAction.None));
            Assert.IsEmpty(log.CommandList);
        }

        [TestMethod]
        public void ReplayAcceptsAnEarlierMinimumApplicationVersion()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-replay-");
            try
            {
                string path = Path.Combine(directory.FullName, "current.replay");
                CommandLog log = CreateLog();
                log.CaptureReplaySave(path, 100).Publish();
                byte[] bytes = File.ReadAllBytes(path);
                int firstFrame = sizeof(int) + BinaryPrimitives.ReadInt32LittleEndian(bytes);
                File.WriteAllBytes(path, ReplaceReplayHeader(bytes, firstFrame, "0.0.0-0", 1));

                log.LoadLog(path, 100);

                Assert.HasCount(1, log.CommandList);
                Assert.AreEqual("current", Assert.IsInstanceOfType<ReplaySaveMarker>(log.CommandList[0]).FileStem);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static byte[] ReplaceReplayHeader(byte[] bytes, int firstFrame, string minimumReaderVersion, int entryCount)
        {
            byte[] header = MemoryPackSerializer.Serialize(new ReplayHeaderFixture(minimumReaderVersion, entryCount));
            byte[] updated = new byte[sizeof(int) + header.Length + bytes.Length - firstFrame];
            BinaryPrimitives.WriteInt32LittleEndian(updated, header.Length);
            header.CopyTo(updated.AsSpan(sizeof(int)));
            bytes.AsSpan(firstFrame).CopyTo(updated.AsSpan(sizeof(int) + header.Length));
            return updated;
        }

        [TestMethod]
        [DataRow(1)]
        [DataRow(3)]
        public void SuspendedCamerasDoNotBlockDueControls(int cameraCount)
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            ReplayCommandBuffer replay = new ReplayCommandBuffer();
            Collection<TestCameraCommand> cameras = new Collection<TestCameraCommand>();
            for (int index = 0; index < cameraCount; index++)
            {
                TestCameraCommand camera = new TestCameraCommand(log, log.Simulator.ClockTime);
                cameras.Add(camera);
                replay.Add(camera);
            }
            TestControlCommand firstControl = new TestControlCommand(log.Simulator.ClockTime);
            TestControlCommand secondControl = new TestControlCommand(log.Simulator.ClockTime);
            replay.Add(firstControl);
            replay.Add(secondControl);
            log.CommandList.Clear();

            log.Update(replay);

            foreach (TestCameraCommand camera in cameras)
                Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(1, firstControl.Executions);
            Assert.AreEqual(1, secondControl.Executions);
            Assert.IsEmpty(replay);
            Assert.HasCount(2, log.CommandList);
            Assert.AreSame(firstControl, log.CommandList[0]);

            log.Update(replay);

            Assert.AreEqual(1, firstControl.Executions);
            Assert.AreEqual(1, secondControl.Executions);
            Assert.IsEmpty(replay);
            Assert.HasCount(2, log.CommandList);
            Assert.AreSame(secondControl, log.CommandList[1]);
        }

        [TestMethod]
        public void SuspendedFutureCameraRemainsQueuedUntilDue()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            double commandTime = log.Simulator.ClockTime + 1;
            TestCameraCommand camera = new TestCameraCommand(log, commandTime);
            TestControlCommand control = new TestControlCommand(commandTime);
            ReplayCommandBuffer replay = new ReplayCommandBuffer { camera, control };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.HasCount(2, replay);
            Assert.AreSame(camera, replay[0]);
            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(0, control.Executions);
            Assert.IsEmpty(log.CommandList);

            log.Simulator.ClockTime = commandTime;
            log.Update(replay);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(1, control.Executions);
            Assert.IsEmpty(replay);
            Assert.HasCount(1, log.CommandList);
            Assert.AreSame(control, log.CommandList[0]);
        }

        [TestMethod]
        public void CameraReplayResumedBeforeDueExecutesCameraNormally()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            double commandTime = log.Simulator.ClockTime + 1;
            TestCameraCommand camera = new TestCameraCommand(log, commandTime);
            TestControlCommand control = new TestControlCommand(commandTime);
            ReplayCommandBuffer replay = new ReplayCommandBuffer { camera, control };
            log.CommandList.Clear();
            log.Update(replay);

            log.CameraReplaySuspended = false;
            log.Simulator.ClockTime = commandTime;
            log.Update(replay);

            Assert.AreEqual(1, camera.Executions);
            Assert.AreEqual(1, control.Executions);
            Assert.IsEmpty(replay);
            Assert.HasCount(2, log.CommandList);
            Assert.AreSame(camera, log.CommandList[0]);
        }

        [TestMethod]
        public void SuspendedCameraOnlyReplayCompletesImmediatelyAndOnlyOnce()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            TestCameraCommand camera = new TestCameraCommand(log, log.Simulator.ClockTime);
            ReplayCommandBuffer replay = new ReplayCommandBuffer { camera };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.IsEmpty(replay);
            Assert.AreEqual(0, camera.Executions);
            Assert.IsEmpty(log.CommandList);
            Assert.IsTrue(log.ReplayComplete);

            log.ReplayComplete = false;
            log.Simulator.ClockTime += 1;
            log.Update(replay);
            Assert.IsFalse(log.ReplayComplete);
        }

        [TestMethod]
        public void SuspendedCameraDoesNotBypassPausedCommandWait()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            TestCameraCommand camera = new TestCameraCommand(log, log.Simulator.ClockTime);
            TestPausedCommand paused = new TestPausedCommand(log, 1);
            TestControlCommand control = new TestControlCommand(log.Simulator.ClockTime);
            ReplayCommandBuffer replay = new ReplayCommandBuffer { camera, paused, control };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(0, paused.Executions);
            Assert.AreEqual(0, control.Executions);
            Assert.HasCount(2, replay);
            Assert.AreSame(paused, replay[0]);
            Assert.AreSame(control, replay[1]);
            Assert.IsEmpty(log.CommandList);
        }

        [TestMethod]
        [DataRow(false, 2, 0)]
        [DataRow(true, 2, 0)]
        public void NativePauseNeverMakesFutureCameraOrControlDue(bool gamePaused, int remainingCommands, int controlExecutions)
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            log.Simulator.GamePaused = gamePaused;
            double commandTime = log.Simulator.ClockTime + 0.25;
            TestCameraCommand camera = new TestCameraCommand(log, commandTime);
            TestControlCommand control = new TestControlCommand(commandTime);
            ReplayCommandBuffer replay = new ReplayCommandBuffer { camera, control };
            log.CommandList.Clear();

            log.Update(replay);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(controlExecutions, control.Executions);
            Assert.HasCount(remainingCommands, replay);
            Assert.HasCount(controlExecutions, log.CommandList);
        }

        private static readonly string[] expected = new[] { "step:1", "first", "second", "step:1", "endpoint" };

        [TestMethod]
        public void ManualReplayCheckpointSkipsMissingAndOverlappingSnapshotsAndSortsOnlyTheSuffix()
        {
            CommandLog log = CreateLog();
            ReplaySaveMarker usable = new ReplaySaveMarker(101, "usable");
            ReplaySaveMarker missing = new ReplaySaveMarker(102, "missing");
            ReplaySaveMarker overlapping = new ReplaySaveMarker(104, "overlapping");
            TestControlCommand later = new TestControlCommand(105);
            TestControlCommand backdated = new TestControlCommand(104);
            ReplaySaveMarker terminal = new ReplaySaveMarker(106, "terminal");
            log.CommandList.Add(usable);
            log.CommandList.Add(missing);
            log.CommandList.Add(overlapping);
            log.CommandList.Add(later);
            log.CommandList.Add(backdated);
            log.CommandList.Add(terminal);

            Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => false));
            int checkpoint = log.FindReplayCheckpoint(marker => marker != missing);
            Assert.AreEqual(0, checkpoint);
            log.PrepareManualReplay(checkpoint + 1);

            Assert.AreSequenceEqual(new IReplayEntry[] { usable }, log.CommandList);
            Assert.AreSequenceEqual(new IReplayEntry[] { missing, overlapping, backdated, later, terminal }, log.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void EqualTimeCommandsDispatchFifoAtEndpointsBeforePositivePhysics()
        {
            CommandLog log = CreateLog();
            List<string> order = new List<string>();
            log.Simulator.ReplayCommandList.Add(new CallbackCommand(101, () => order.Add("first")));
            log.Simulator.ReplayCommandList.Add(new CallbackCommand(101, () => order.Add("second")));
            log.Simulator.ReplayCommandList.Add(new CallbackCommand(102, () => order.Add("endpoint")));
            log.BeginReplay(false, 0);

            ReplayUpdateResult result = Schedule(log, 2, ReplayWaitMode.Accelerated, step => order.Add($"step:{step}"));

            Assert.AreSequenceEqual(expected, order);
            Assert.AreEqual(2d, result.ConsumedClockSeconds);
            Assert.AreEqual(0d, result.PendingClockSeconds);
            Assert.AreEqual(ReplayPlaybackState.Complete, result.Status);
            Assert.IsTrue(log.ReplayComplete);
            Assert.IsFalse(log.ReplayActive);
        }

        [TestMethod]
        [DataRow(0d)]
        [DataRow(3d)]
        public void EqualTimeBurstRetainsBudgetWorkEvenWithoutElapsedRemainder(double elapsed)
        {
            CommandLog log = CreateLog();
            List<int> executions = new List<int>();
            for (int index = 0; index < 600; index++)
            {
                int identity = index;
                log.Simulator.ReplayCommandList.Add(new CallbackCommand(100, () => executions.Add(identity)));
            }
            log.BeginReplay(false, 0);

            ReplayUpdateResult first = Schedule(log, elapsed, ReplayWaitMode.Accelerated);
            Assert.HasCount(256, executions);
            Assert.AreEqual(100d, log.Simulator.ClockTime);
            Assert.AreEqual(elapsed, first.PendingClockSeconds);
            Assert.IsTrue(first.WorkBudgetPending);
            Assert.IsTrue(log.PendingReplayWork);
            Assert.HasCount(344, log.Simulator.ReplayCommandList);
            ReplayUpdateResult second = Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.HasCount(512, executions);
            Assert.HasCount(88, log.Simulator.ReplayCommandList);
            Assert.IsTrue(second.WorkBudgetPending);
            ReplayUpdateResult third = Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.HasCount(600, executions);
            for (int index = 0; index < executions.Count; index++)
                Assert.AreEqual(index, executions[index]);
            Assert.AreEqual(elapsed, third.ConsumedClockSeconds);
            Assert.AreEqual(0d, third.PendingClockSeconds);
            Assert.IsFalse(third.WorkBudgetPending);
            Assert.AreEqual(ReplayPlaybackState.Complete, third.Status);
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void TakeoverAfterPartialBatchClearsCursorBeforeNextReplay()
        {
            CommandLog log = CreateLog();
            for (int index = 0; index < 300; index++)
                log.Simulator.ReplayCommandList.Add(new TestControlCommand(100));
            log.BeginReplay(false, 0);
            using (IEnumerator<IReplayEntry> pending = log.Simulator.ReplayCommandList.GetEnumerator())
            {
                Assert.IsTrue(pending.MoveNext());
                Assert.IsTrue(Schedule(log, 0, ReplayWaitMode.Accelerated).WorkBudgetPending);
                Assert.ThrowsExactly<InvalidOperationException>(() => pending.MoveNext());
            }
            Assert.ThrowsExactly<InvalidOperationException>(() => log.PrepareManualReplay(0));
            Assert.HasCount(44, log.Simulator.ReplayCommandList);

            log.TakeOverReplay();
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
            TestControlCommand next = new TestControlCommand(100);
            log.Simulator.ReplayCommandList.Add(next);
            log.BeginReplay(false, 0);

            Assert.AreEqual(ReplayPlaybackState.Complete, Schedule(log, 0, ReplayWaitMode.Accelerated).Status);
            Assert.AreEqual(1, next.Executions);
            Assert.HasCount(257, log.CommandList);
            Assert.AreSame(next, log.CommandList[^1]);
        }

        [TestMethod]
        public void SkippedCameraBurstAlsoConsumesCommandBudget()
        {
            CommandLog log = CreateLog();
            for (int index = 0; index < 300; index++)
                log.Simulator.ReplayCommandList.Add(new TestCameraCommand(log, 100));
            log.CommandList.Clear();
            log.CameraReplaySuspended = true;
            log.BeginReplay(false, 0);

            ReplayUpdateResult result = Schedule(log, 0, ReplayWaitMode.Accelerated);

            Assert.HasCount(44, log.Simulator.ReplayCommandList);
            Assert.IsTrue(result.WorkBudgetPending);
            Assert.IsEmpty(log.CommandList);
            Assert.AreEqual(ReplayPlaybackState.Complete, Schedule(log, 0, ReplayWaitMode.Accelerated).Status);
        }

        [TestMethod]
        public void NativeSubstepBudgetRetainsExactRemainingElapsed()
        {
            CommandLog log = CreateLog();
            for (int index = 1; index <= 300; index++)
                log.Simulator.ReplayCommandList.Add(new TestControlCommand(100 + index));
            log.BeginReplay(false, 0);

            ReplayUpdateResult first = Schedule(log, 305, ReplayWaitMode.Accelerated);

            Assert.AreEqual(256d, first.ConsumedClockSeconds);
            Assert.AreEqual(49d, first.PendingClockSeconds);
            Assert.AreEqual(356d, log.Simulator.ClockTime);
            Assert.IsTrue(first.WorkBudgetPending);
            ReplayUpdateResult final = Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(49d, final.ConsumedClockSeconds);
            Assert.AreEqual(405d, log.Simulator.ClockTime);
            Assert.HasCount(300, log.CommandList);
            Assert.AreEqual(ReplayPlaybackState.Complete, final.Status);
        }

        [TestMethod]
        [DataRow(103.999, 1)]
        [DataRow(104d, 0)]
        [DataRow(104.001, 0)]
        public void CutoffIsExclusiveAndRetainsPreciselyUnconsumedTime(double commandTime, int executions)
        {
            CommandLog log = CreateLog();
            TestControlCommand command = new TestControlCommand(commandTime);
            log.Simulator.ReplayCommandList.Add(command);
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(105));
            log.BeginReplay(true, 1);

            ReplayUpdateResult result = Schedule(log, 7, ReplayWaitMode.Accelerated);

            Assert.AreEqual(executions, command.Executions);
            Assert.AreEqual(104d, log.Simulator.ClockTime);
            Assert.AreEqual(4d, result.ConsumedClockSeconds, 1e-9);
            Assert.AreEqual(3d, result.PendingClockSeconds, 1e-9);
            Assert.AreEqual(ReplayPlaybackState.Cutoff, result.Status);
            Assert.IsTrue(log.ReplayCutoff);
            Assert.IsFalse(log.ReplayComplete);
            Assert.AreEqual(0d, Schedule(log, 20, ReplayWaitMode.Accelerated).ConsumedClockSeconds);
        }

        [TestMethod]
        [DataRow(false, 0d, 105d, 1)]
        [DataRow(false, 100d, 105d, 1)]
        [DataRow(true, 0d, 105d, 0)]
        [DataRow(true, 100d, 100d, 0)]
        public void DisabledAndClampedCutoffsHaveExplicitBoundaries(bool enabled, double margin, double clock, int executions)
        {
            CommandLog log = CreateLog();
            TestControlCommand command = new TestControlCommand(105);
            log.Simulator.ReplayCommandList.Add(command);
            log.BeginReplay(enabled, margin);

            Schedule(log, 5, ReplayWaitMode.Accelerated);

            Assert.AreEqual(clock, log.Simulator.ClockTime);
            Assert.AreEqual(executions, command.Executions);
            Assert.AreEqual(enabled, log.ReplayCutoff);
        }

        [TestMethod]
        [DoNotParallelize]
        [DataRow(true, false, false, false)]
        [DataRow(true, true, false, true)]
        [DataRow(true, false, true, true)]
        [DataRow(false, true, false, true)]
        [DataRow(false, false, false, true)]
        public void AngleCockCommandTakesOverWithoutReleasingIndependentPause(bool cutoff, bool userPause, bool pendingEvent, bool expectedPause)
        {
            CommandLog log = CreateLog();
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(101));
            log.BeginReplay(cutoff, 1);
            Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(cutoff, log.ReplayCutoff);
            if (userPause)
                log.SuspendReplay();
            if (pendingEvent)
            {
                Activity activity = (Activity)RuntimeHelpers.GetUninitializedObject(typeof(Activity));
                typeof(Activity).GetField("triggeredEvent", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(activity, new EventCategorySystemWrapper("test", "pending"));
                typeof(Simulation).GetProperty(nameof(Simulation.ActivityRun)).SetValue(log.Simulator, activity);
            }
            log.Simulator.GamePaused = true;

            MSTSWagon wagon = (MSTSWagon)RuntimeHelpers.GetUninitializedObject(typeof(MSTSWagon));
            AirSinglePipe brake = (AirSinglePipe)RuntimeHelpers.GetUninitializedObject(typeof(AirSinglePipe));
            typeof(TrainCar).GetProperty(nameof(TrainCar.BrakeSystem)).SetValue(wagon, brake);
            log.SetCarOperation(wagon, CarOperation.FrontAngleCock, true);

            Assert.IsTrue(brake.AngleCockAOpen);
            Assert.IsEmpty(log.CommandList);
            Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave("unsupported.replay", log.Simulator.ClockTime));
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
            Assert.IsFalse(log.ReplayActive);
            Assert.AreEqual(expectedPause, log.Simulator.GamePaused);
            Assert.AreEqual(userPause, log.ManuallySuspended);
        }

        [TestMethod]
        public void ContinueRetainsSuffixAndDebtWhileTakeoverRetainsOnlyAppliedHistoryAndCamera()
        {
            CommandLog log = CreateLog();
            log.CameraReplaySuspended = true;
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(101));
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(102));
            log.BeginReplay(true, 1);
            Schedule(log, 4, ReplayWaitMode.Accelerated);
            log.SuspendReplay();
            log.ContinueReplay();

            Assert.AreEqual(ReplayPlaybackState.Suspended, log.Status);
            Assert.AreEqual(0d, Schedule(log, 99, ReplayWaitMode.Accelerated).ConsumedClockSeconds);
            log.ResumeReplay();
            ReplayUpdateResult completed = Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(3d, completed.ConsumedClockSeconds);
            Assert.AreEqual(104d, log.Simulator.ClockTime);
            Assert.HasCount(2, log.CommandList);
            Assert.AreEqual(ReplayPlaybackState.Complete, completed.Status);

            log.Simulator.ReplayCommandList.Add(new TestControlCommand(105));
            log.BeginReplay(true, 0);
            Schedule(log, 4, ReplayWaitMode.Accelerated);
            log.TakeOverReplay();
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
            Assert.HasCount(2, log.CommandList);
            Assert.IsTrue(log.CameraReplaySuspended);
            Assert.IsFalse(log.ReplayComplete);
            Assert.IsFalse(log.PendingReplayWork);
            Assert.AreEqual(ReplayPlaybackState.Inactive, log.Status);
        }

        [TestMethod]
        public void RealTimeWaitRetainsDebtAndAcceleratedWaitConsumesNoSimulatedTime()
        {
            CommandLog log = CreateLog();
            TestPausedCommand pause = new TestPausedCommand(log, 60) { ClockTime = 101 };
            log.CommandList.Clear();
            log.Simulator.ReplayCommandList.Add(pause);
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(102));
            log.BeginReplay(false, 0);

            ReplayUpdateResult waiting = Schedule(log, 4, ReplayWaitMode.RealTime);
            Assert.AreEqual(1d, waiting.ConsumedClockSeconds);
            Assert.AreEqual(3d, waiting.PendingClockSeconds);
            Assert.AreEqual(ReplayPlaybackState.Waiting, waiting.Status);
            Assert.AreEqual(3d, Schedule(log, 100, ReplayWaitMode.RealTime).PendingClockSeconds);
            ReplayUpdateResult completed = Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(3d, completed.ConsumedClockSeconds);
            Assert.AreEqual(1, pause.Executions);
            Assert.AreEqual(104d, log.Simulator.ClockTime);
            Assert.AreEqual(ReplayPlaybackState.Complete, completed.Status);
        }

        [TestMethod]
        public void ManualSuspensionPreservesNativePauseAndDoesNotAcceptNewElapsed()
        {
            CommandLog log = CreateLog();
            TestPausedCommand pause = new TestPausedCommand(log, 0) { ClockTime = 101 };
            log.CommandList.Clear();
            log.Simulator.ReplayCommandList.Add(pause);
            log.BeginReplay(false, 0);
            log.SuspendReplay();
            log.Simulator.GamePaused = true;

            ReplayUpdateResult suspended = Schedule(log, 5, ReplayWaitMode.Accelerated);
            Assert.AreEqual(0d, suspended.PendingClockSeconds);
            Assert.AreEqual(ReplayPlaybackState.Suspended, suspended.Status);
            log.ResumeReplay();
            Assert.IsTrue(log.Simulator.GamePaused);
            Assert.AreEqual(ReplayPlaybackState.Blocked, Schedule(log, 5, ReplayWaitMode.Accelerated).Status);
            Assert.AreEqual(0, pause.Executions);
        }

        [TestMethod]
        [DataRow(100.25, false, 1)]
        [DataRow(100.51, false, 0)]
        [DataRow(100.25, true, 0)]
        public void MatchingNativeAcknowledgmentToleranceCannotBypassCutoffOrFutureHead(double commandTime, bool cutoff, int executions)
        {
            CommandLog log = CreateLog();
            NativeResumeCommand pause = new NativeResumeCommand(log, true) { ClockTime = commandTime };
            log.CommandList.Clear();
            log.Simulator.ReplayCommandList.Add(pause);
            log.BeginReplay(cutoff, cutoff ? 0.1 : 0);
            log.Simulator.GamePaused = true;

            Schedule(log, 10, ReplayWaitMode.Accelerated);

            Assert.AreEqual(executions, pause.Executions);
            Assert.AreEqual(100d, log.Simulator.ClockTime);
            Assert.AreEqual(executions == 0, log.Simulator.GamePaused);
            Assert.IsFalse(log.ReplayCutoff);
        }

        [TestMethod]
        [DataRow(100d, true)]
        [DataRow(100.1d, false)]
        public void NativePauseConsumesOnlyDueSuspendedCamerasBeforeAcknowledgment(double cameraTime, bool acknowledged)
        {
            CommandLog log = CreateLog();
            TestCameraCommand camera = new TestCameraCommand(log, cameraTime);
            NativeResumeCommand resume = new NativeResumeCommand(log, true) { ClockTime = 100.25 };
            log.CommandList.Clear();
            log.Simulator.ReplayCommandList.Add(camera);
            log.Simulator.ReplayCommandList.Add(resume);
            log.BeginReplay(false, 0);
            log.CameraReplaySuspended = true;
            log.Simulator.GamePaused = true;

            ReplayUpdateResult result = Schedule(log, 2, ReplayWaitMode.Accelerated);

            Assert.AreEqual(0, camera.Executions);
            Assert.AreEqual(acknowledged ? 1 : 0, resume.Executions);
            Assert.HasCount(acknowledged ? 0 : 2, log.Simulator.ReplayCommandList);
            Assert.HasCount(acknowledged ? 1 : 0, log.CommandList);
            Assert.AreEqual(!acknowledged, log.Simulator.GamePaused);
            Assert.AreEqual(100d, log.Simulator.ClockTime);
            Assert.AreEqual(0d, result.ConsumedClockSeconds);
            Assert.AreEqual(0d, result.PendingClockSeconds);
            Assert.AreEqual(acknowledged ? ReplayPlaybackState.Complete : ReplayPlaybackState.Blocked, result.Status);
        }

        [TestMethod]
        public void MatchingAcknowledgmentNeverLeapfrogsEarlierNonAcknowledgment()
        {
            CommandLog log = CreateLog();
            TestControlCommand head = new TestControlCommand(100.1);
            NativeResumeCommand resume = new NativeResumeCommand(log, true) { ClockTime = 100.2 };
            log.CommandList.Clear();
            log.Simulator.ReplayCommandList.Add(head);
            log.Simulator.ReplayCommandList.Add(resume);
            log.BeginReplay(false, 0);
            log.Simulator.GamePaused = true;

            ReplayUpdateResult result = Schedule(log, 2, ReplayWaitMode.Accelerated);

            Assert.AreEqual(ReplayPlaybackState.Blocked, result.Status);
            Assert.AreEqual(0, head.Executions);
            Assert.AreEqual(0, resume.Executions);
            Assert.AreEqual(0d, result.PendingClockSeconds);
        }

        [TestMethod]
        public void CommandFailureIsLatchedBeforeRedoAndCannotRetryAutomatically()
        {
            CommandLog log = CreateLog();
            int attempts = 0;
            log.Simulator.ReplayCommandList.Add(new CallbackCommand(101, () =>
            {
                attempts++;
                Assert.AreEqual(ReplayPlaybackState.Failed, log.Status);
                throw new InvalidOperationException("Expected replay failure.");
            }));
            log.BeginReplay(false, 0);

            Assert.ThrowsExactly<InvalidOperationException>(() => Schedule(log, 3, ReplayWaitMode.Accelerated));
            ReplayUpdateResult failed = Schedule(log, 5, ReplayWaitMode.Accelerated);

            Assert.AreEqual(1, attempts);
            Assert.AreEqual(ReplayPlaybackState.Failed, failed.Status);
            Assert.AreEqual(2d, failed.PendingClockSeconds);
            Assert.AreEqual(0d, failed.ConsumedClockSeconds);
            Assert.HasCount(1, log.Simulator.ReplayCommandList);
            Assert.IsEmpty(log.CommandList);
            Assert.IsFalse(log.ReplayComplete);
        }

        [TestMethod]
        public void ClockChangingCommandIsRecordedOnceAndBlocksFurtherPhysics()
        {
            CommandLog log = CreateLog();
            log.Simulator.ReplayCommandList.Add(new CallbackCommand(101, () => log.Simulator.ClockTime = 90));
            log.BeginReplay(false, 0);

            ReplayUpdateResult result = Schedule(log, 3, ReplayWaitMode.Accelerated);

            Assert.AreEqual(ReplayPlaybackState.Blocked, result.Status);
            Assert.AreEqual(1d, result.ConsumedClockSeconds);
            Assert.AreEqual(2d, result.PendingClockSeconds);
            Assert.HasCount(1, log.CommandList);
            Assert.AreEqual(0d, Schedule(log, 2, ReplayWaitMode.Accelerated).ConsumedClockSeconds);
        }

        [TestMethod]
        public void LiveControlTakesOverButCameraSaveAndRedoDoNot()
        {
            CommandLog log = CreateLog();
            log.Simulator.ReplayCommandList.Add(new CallbackCommand(100, () => _ = new TestPausedCommand(log, 0)));
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(101));
            log.BeginReplay(false, 0);
            Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.IsTrue(log.ReplayActive);
            Assert.HasCount(2, log.CommandList);
            _ = new TestCameraCommand(log, 100);
            log.CommandList.Add(new ReplaySaveMarker(log.Simulator.ClockTime, "marker"));
            Assert.IsTrue(log.ReplayActive);

            _ = new TestPausedCommand(log, 0);

            Assert.IsFalse(log.ReplayActive);
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
            Assert.HasCount(5, log.CommandList);
        }

        [TestMethod]
        public void EmptyAndPausedOnlyReplaysCompleteOnceWithoutCutoff()
        {
            CommandLog log = CreateLog();
            log.BeginReplay(true, 100);
            Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
            Assert.IsFalse(log.ReplayCutoff);
            Assert.IsTrue(log.ReplayComplete);
            log.ReplayComplete = false;
            Schedule(log, 0, ReplayWaitMode.Accelerated);
            Assert.IsFalse(log.ReplayComplete);
            TestPausedCommand command = new TestPausedCommand(log, 60);
            log.CommandList.Clear();
            log.Simulator.ReplayCommandList.Add(command);
            log.BeginReplay(false, 0);
            Assert.AreEqual(ReplayPlaybackState.Complete, Schedule(log, 0, ReplayWaitMode.Accelerated).Status);
            Assert.AreEqual(1, command.Executions);
            Assert.IsTrue(log.ReplayComplete);
        }

        [TestMethod]
        public void FutureOnlyReplayAcceptsNewTimeAndFreezesEndAtBegin()
        {
            CommandLog log = CreateLog();
            TestControlCommand command = new TestControlCommand(105);
            log.Simulator.ReplayCommandList.Add(command);
            log.BeginReplay(false, 0);
            Assert.IsFalse(log.PendingReplayWork);
            Assert.AreEqual(105d, log.ReplayEndsAt);
            command.ClockTime = 106;
            Schedule(log, 1, ReplayWaitMode.Accelerated);
            Assert.AreEqual(105d, log.ReplayEndsAt);
            Assert.AreEqual(101d, log.Simulator.ClockTime);
            Assert.IsFalse(log.PendingReplayWork);
        }

        [TestMethod]
        public void FractionalUpdatesAtLargeClockDrainDebtWithoutFalseDiscontinuity()
        {
            CommandLog log = CreateLog();
            log.Simulator.ClockTime = 43200;
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(43201));
            log.BeginReplay(false, 0);
            for (int index = 0; index < 10; index++)
            {
                ReplayUpdateResult result = Schedule(log, 0.1, ReplayWaitMode.Accelerated);
                Assert.AreEqual(0d, result.PendingClockSeconds);
                Assert.AreEqual(0.1, result.ConsumedClockSeconds, 1e-12);
                Assert.AreNotEqual(ReplayPlaybackState.Blocked, result.Status);
                Assert.AreNotEqual(ReplayPlaybackState.Failed, result.Status);
            }
            ReplayUpdateResult completed = Schedule(log, 0.1, ReplayWaitMode.Accelerated);
            Assert.AreEqual(ReplayPlaybackState.Complete, completed.Status);
            Assert.AreEqual(0d, completed.PendingClockSeconds);
            Assert.HasCount(1, log.CommandList);
            Assert.AreEqual(1.1, log.Simulator.GameTime, 1e-12);
        }

        [TestMethod]
        public void ReplayOwnedNativeCommandConstructionPreservesSuffix()
        {
            CommandLog log = CreateLog();
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(101));
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(102));
            log.BeginReplay(false, 0);

            ReplayUpdateResult result = Schedule(log, 2, ReplayWaitMode.Accelerated, step =>
            {
                _ = new TestPausedCommand(log, 0);
                Assert.IsTrue(log.ReplayActive);
                Assert.IsNotEmpty(log.Simulator.ReplayCommandList);
            });

            Assert.AreEqual(ReplayPlaybackState.Complete, result.Status);
            Assert.HasCount(4, log.CommandList);
            Assert.IsEmpty(log.Simulator.ReplayCommandList);
        }

        [TestMethod]
        public void NativeFailureCannotRetryAndManualMenuCannotReactivateCompletedReplay()
        {
            CommandLog log = CreateLog();
            log.Simulator.ReplayCommandList.Add(new TestControlCommand(101));
            log.BeginReplay(false, 0);
            Assert.ThrowsExactly<InvalidOperationException>(() => Schedule(log, 3, ReplayWaitMode.Accelerated, _ => throw new InvalidOperationException("Expected native failure.")));
            Assert.AreEqual(ReplayPlaybackState.Failed, Schedule(log, 10, ReplayWaitMode.Accelerated).Status);
            Assert.AreEqual(100d, log.Simulator.ClockTime);
            log.TakeOverReplay();
            log.BeginReplay(false, 0);
            log.SuspendReplay();
            Assert.IsTrue(log.ManuallySuspended);
            Assert.IsFalse(log.ReplayActive);
            Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
            log.ResumeReplay();
            Assert.IsFalse(log.ReplayActive);
        }

        [TestMethod]
        [DataRow(-1d)]
        [DataRow(double.NaN)]
        [DataRow(double.PositiveInfinity)]
        public void InvalidElapsedPauseAndWaitModesAreRejected(double elapsed)
        {
            CommandLog log = CreateLog();
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => log.BeginReplay(false, elapsed));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Schedule(log, elapsed, ReplayWaitMode.Accelerated));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Schedule(log, 0, (ReplayWaitMode)123));
        }

        private static CommandLog CreateLog()
        {
            Simulation simulator = (Simulation)RuntimeHelpers.GetUninitializedObject(typeof(Simulation));
            simulator.ClockTime = 100;
            typeof(Simulation).GetField("<ReplayCommandList>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(simulator, new ReplayCommandBuffer());
            CommandLog log = new CommandLog(simulator) { PauseState = ReplayPauseState.Done };
            simulator.Log = log;
            return log;
        }

        private static ReplayUpdateResult Schedule(CommandLog log, double elapsed, ReplayWaitMode mode)
        {
            return Schedule(log, elapsed, mode, _ => { });
        }

        private static ReplayUpdateResult Schedule(CommandLog log, double elapsed, ReplayWaitMode mode, Action<double> onStep)
        {
            Action<double> nativeStep = step =>
            {
                Assert.IsFalse(log.Simulator.GamePaused);
                onStep(step);
                typeof(Simulation).GetProperty(nameof(Simulation.GameTime)).SetValue(log.Simulator, log.Simulator.GameTime + step);
                log.Simulator.ClockTime += step;
            };
            MethodInfo method = typeof(CommandLog).GetMethod("Update", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(double), typeof(ReplayWaitMode), typeof(Action<double>) }, null);
            try
            {
                return (ReplayUpdateResult)method.Invoke(log, new object[] { elapsed, mode, nativeStep });
            }
            catch (TargetInvocationException exception)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }

        private sealed class CallbackCommand : ICommand
        {
            private readonly Action action;
            public double ClockTime { get; set; }

            public CallbackCommand(double time, Action action)
            {
                ClockTime = time;
                this.action = action;
            }

            public void Redo() => action();
            public void Report() { }
        }

        private sealed class NativeResumeCommand : PausedCommand
        {
            private readonly CommandLog log;
            private readonly bool matches;
            public int Executions { get; private set; }

            public NativeResumeCommand(CommandLog log, bool matches) : base(log, 0)
            {
                this.log = log;
                this.matches = matches;
            }

            public override bool CanResumeActivity(Activity activity) => matches;

            public override void Redo()
            {
                Executions++;
                log.Simulator.GamePaused = false;
            }
        }

        private sealed class TestControlCommand : ICommand
        {
            public double ClockTime { get; set; }
            public int Executions { get; private set; }

            public TestControlCommand(double time)
            {
                ClockTime = time;
            }

            public void Redo()
            {
                Executions++;
            }

            public void Report()
            {
            }
        }

        private sealed class TestCameraCommand : CameraCommand
        {
            public int Executions { get; private set; }

            public TestCameraCommand(CommandLog log, double time) : base(log)
            {
                ClockTime = time;
            }

            public override void Redo()
            {
                Executions++;
            }
        }

        private sealed class TestPausedCommand : PausedCommand
        {
            public int Executions { get; private set; }

            public TestPausedCommand(CommandLog log, double pauseDuration) : base(log, pauseDuration)
            {
            }

            public override void Redo()
            {
                Executions++;
            }
        }

        public TestContext TestContext { get; set; }
    }
}