using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class PeriodicCommandJournalTests
    {
        [TestMethod]
        [DataRow(int.MaxValue - 2, true)]
        [DataRow(int.MaxValue - 1, false)]
        [DataRow(int.MaxValue, false)]
        public void UncouplePayloadRejectsNumbersThatExhaustNativeAllocation(int number, bool valid)
        {
            UncoupleInput input = new UncoupleInput(100)
            {
                DetachedTrainNumber = number,
                Request = new UncoupleRequest
                {
                    TrainNumber = 0, ControlMode = TrainControlMode.Explorer, ConsistFingerprint = "consist",
                    LeadCarId = "front", LeadRearCab = false, FrontCarId = "front", RearCarId = "rear", CircuitIndex = 1,
                    FrontDirection = (TrackDirection)0, RearDirection = (TrackDirection)0, FrontOffset = 10, RearOffset = 5,
                },
            };
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);
            if (valid)
                Assert.AreEqual(number, Assert.IsInstanceOfType<UncoupleInput>(JournalPayloadCodec.DecodeInput(kind, payload)).DetachedTrainNumber);
            else
                Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(kind, payload));
        }

        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        public async Task SaveMarkerAcknowledgementRequiresDurableBatchAsync(bool invalidate, bool shutdown)
        {
            string path = Path.GetFullPath($"periodic-marker-{Guid.NewGuid():N}.bin");
            CancellationToken token = TestContext.CancellationToken;
            Guid checkpoint = Guid.NewGuid();
            Guid nextCheckpoint = Guid.NewGuid();
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100,
                        new ManualTimeProvider(), token).ConfigureAwait(false);
                    stream.BlockFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        Task<bool> marker = journal.RecordSaveMarkerUntilDurable(new JournalSaveMarker(100, checkpoint));
                        await PulseUntilAsync(journal, 100, () => stream.Attempts.Count == 1).ConfigureAwait(false);
                        Assert.IsFalse(marker.IsCompleted, "A submitted but blocked batch is not durable.");
                        Task<bool> nextMarker = journal.RecordSaveMarkerUntilDurable(new JournalSaveMarker(100, nextCheckpoint));
                        Assert.IsFalse(nextMarker.IsCompleted, "A second marker should be accepted while the first write is blocked.");
                        if (invalidate)
                            journal.Invalidate(CommandJournalStopReason.UnsupportedCommand);
                        Task<CommandJournalStopResult> stopping = shutdown ? journal.StopAsync(100) : null;
                        stream.BlockFirstBatch.TrySetResult();
                        if (stopping != null)
                            await stopping.WaitAsync(token).ConfigureAwait(false);
                        else
                            await PulseUntilAsync(journal, 100, () => marker.IsCompleted && nextMarker.IsCompleted).ConfigureAwait(false);
                        Assert.IsTrue(await marker.WaitAsync(token).ConfigureAwait(false));
                        Assert.AreEqual(!invalidate, await nextMarker.WaitAsync(token).ConfigureAwait(false));
                    }
                    finally
                    {
                        stream.BlockFirstBatch.TrySetResult();
                        await journal.StopAsync(100).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.AreSequenceEqual(invalidate ? [checkpoint] : new[] { checkpoint, nextCheckpoint },
                    batches.SelectMany(batch => batch.Inputs).OfType<JournalSaveMarker>().Select(marker => marker.CheckpointId).ToArray());
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task SaveMarkerAcknowledgementRejectsUnpersistedMarkerAsync(bool rejectWrite)
        {
            string path = Path.GetFullPath($"periodic-marker-failure-{Guid.NewGuid():N}.bin");
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100,
                        new ManualTimeProvider(), token).ConfigureAwait(false);
                    try
                    {
                        Task<bool> marker = journal.RecordSaveMarkerUntilDurable(new JournalSaveMarker(100, Guid.NewGuid()));
                        Assert.IsFalse(marker.IsCompleted);
                        stream.RejectWrites = rejectWrite;
                        if (!rejectWrite)
                            journal.Invalidate(CommandJournalStopReason.UnsupportedCommand);

                        CommandJournalStopResult result = await journal.StopAsync(100).WaitAsync(token).ConfigureAwait(false);
                        Assert.AreEqual(rejectWrite ? CommandJournalStopReason.WriteFailure : CommandJournalStopReason.UnsupportedCommand, result.Reason);
                        Assert.AreEqual(rejectWrite, !stream.Attempts.IsEmpty);
                        Assert.IsFalse(await marker.WaitAsync(token).ConfigureAwait(false));
                    }
                    finally
                    {
                        await journal.StopAsync(100).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.IsEmpty(batches);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DoNotParallelize]
        public async Task LogsEachSkippedCommandOnceButRecordsOnlyOneLimitationAsync()
        {
            string path = Path.GetFullPath($"periodic-skipped-{Guid.NewGuid():N}.bin");
            Guid sessionId = Guid.NewGuid();
            try
            {
                using (StringWriter output = new StringWriter())
                using (TextWriterTraceListener listener = new TextWriterTraceListener(output))
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), 100,
                        new ManualTimeProvider(), TestContext.CancellationToken).ConfigureAwait(false);
                    Trace.Listeners.Add(listener);
                    try
                    {
                        journal.NoteSkippedCommand(100, "Horn (press)");
                        journal.NoteSkippedCommand(101, "Horn (press)");
                        journal.NoteSkippedCommand(102, "Alerter (release)");
                        journal.NoteSkippedCommand(103, null);
                        journal.NoteSkippedCommand(104, " ");
                        journal.NoteSkippedCommand(105, "Alerter (release)");
                        CommandJournalStopResult result = await journal.StopAsync(106).ConfigureAwait(false);
                        Assert.AreEqual(CommandJournalStopReason.Clean, result.Reason);
                        Assert.AreEqual(1, result.FinalBatchInputCount);
                        journal.NoteSkippedCommand(107, "After stop");
                    }
                    finally
                    {
                        Trace.Listeners.Remove(listener);
                    }

                    string[] warnings = output.ToString().Split(Environment.NewLine)
                        .Where(line => line.Contains($"Recovery recording skipped an unsupported command: session={sessionId:N}", StringComparison.Ordinal)).ToArray();
                    Assert.HasCount(3, warnings);
                    Assert.Contains("command=Horn (press); clock=100.", warnings[0]);
                    Assert.Contains("command=Alerter (release); clock=102.", warnings[1]);
                    Assert.Contains("command=<unspecified>; clock=103.", warnings[2]);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DoNotParallelize]
        [DataRow(false, null)]
        [DataRow(true, null)]
        [DataRow(true, "Alerter (press)")]
        [DataRow(true, "Horn (release)")]
        public async Task ReportsOnlyTheFirstEarlyStopInTraceAsync(bool stopEarly, string command)
        {
            CommandJournalStopReason reason = command == null ? CommandJournalStopReason.ClockDiscontinuity : CommandJournalStopReason.UnsupportedCommand;
            string path = Path.GetFullPath($"periodic-trace-{Guid.NewGuid():N}.bin");
            Guid sessionId = Guid.NewGuid();
            try
            {
                using (StringWriter output = new StringWriter())
                {
                    using (TextWriterTraceListener listener = new TextWriterTraceListener(output))
                    {
                        using (ControlledFileStream stream = new ControlledFileStream(path))
                        {
                            Trace.Listeners.Add(listener);
                            try
                            {
                                PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), 100,
                                    new ManualTimeProvider(), TestContext.CancellationToken).ConfigureAwait(false);
                                if (stopEarly)
                                {
                                    if (command == null)
                                        journal.Invalidate(reason);
                                    else
                                        journal.Invalidate(reason, command);
                                    journal.Invalidate(CommandJournalStopReason.UnsupportedCommand, "Later input");
                                }
                                await journal.StopAsync(100).ConfigureAwait(false);
                            }
                            finally
                            {
                                Trace.Listeners.Remove(listener);
                            }

                            string[] warnings = output.ToString().Split(Environment.NewLine).Where(line => line.Contains($"Recovery recording stopped early: session={sessionId:N}", StringComparison.Ordinal)).ToArray();
                            Assert.HasCount(stopEarly ? 1 : 0, warnings);
                            if (stopEarly)
                            {
                                string commandField = command == null ? string.Empty : $"; command={command}";
                                Assert.Contains($"journal='{path}'; reason={reason}{commandField}; last acknowledged clock=100.", warnings[0]);
                            }
                        }
                    }
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task PeriodicFailureRetriesIdenticalFrameAndStopsOnThirdCycleAsync()
        {
            string path = $"periodic-brake-{Guid.NewGuid():N}.bin";
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, time, TestContext.CancellationToken).ConfigureAwait(false);
                    try
                    {
                        stream.RejectWrites = true;
                        journal.Record(BrakeValue(101, 0.4f));
                        time.Advance(TimeSpan.FromSeconds(9));
                        journal.CommitAtBoundary(101);
                        Assert.IsEmpty(stream.Attempts);

                        time.Advance(TimeSpan.FromSeconds(1));
                        await PulseUntilAsync(journal, 101, () => stream.Attempts.Count >= 2).ConfigureAwait(false);
                        journal.Record(BrakeValue(102, 0.6f));
                        Assert.IsNull(journal.Failure);

                        time.Advance(TimeSpan.FromSeconds(10));
                        await PulseUntilAsync(journal, 102, () => stream.Attempts.Count >= 4).ConfigureAwait(false);
                        Assert.IsNull(journal.Failure);

                        time.Advance(TimeSpan.FromSeconds(10));
                        await PulseUntilAsync(journal, 103, () => journal.Failure.HasValue).ConfigureAwait(false);
                        Assert.AreEqual(CommandJournalStopReason.WriteFailure, journal.Failure);
                        time.Advance(TimeSpan.FromMinutes(1));
                        journal.CommitAtBoundary(104);
                        CommandJournalStopResult stop = await journal.StopAsync(104).ConfigureAwait(false);
                        Assert.AreEqual(CommandJournalStopReason.WriteFailure, stop.Reason);
                        Assert.AreEqual(2, stop.UnpersistedInputCount);
                        byte[][] attempts = stream.Attempts.ToArray();
                        Assert.HasCount(6, attempts);
                        foreach (byte[] attempt in attempts.Skip(1))
                            Assert.AreSequenceEqual(attempts[0], attempt);
                    }
                    finally
                    {
                        await journal.StopAsync(104).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> committed = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, committed.Add, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.IsEmpty(committed);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ShutdownJoinsThresholdWriteAndOnlyDrainsValidPendingBatchAsync(bool overflow)
        {
            const int threshold = 256;
            string path = $"periodic-brake-{Guid.NewGuid():N}.bin";
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, new ManualTimeProvider(), TestContext.CancellationToken).ConfigureAwait(false);
                    try
                    {
                        stream.BlockFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        for (int i = 0; i < threshold; i++)
                            journal.Record(BrakeValue(101, 0.4f));
                        await PulseUntilAsync(journal, 101, () => stream.Attempts.Count == 1).ConfigureAwait(false);

                        int followingInputs = overflow ? JournalFile.MaxInputsPerBatch - threshold : 1;
                        for (int i = 0; i < followingInputs; i++)
                            journal.Record(BrakeValue(102, 0.6f));
                        if (overflow)
                            journal.Record(BrakeValue(102, 0.7f));
                        journal.CommitAtBoundary(102);
                        Task<CommandJournalStopResult> stopping = journal.StopAsync(102);
                        Assert.IsFalse(stopping.IsCompleted, "Shutdown must join the in-flight stream operation.");
                        Assert.HasCount(1, stream.Attempts, "No I/O may overlap the frozen batch.");
                        stream.BlockFirstBatch.SetResult();
                        CommandJournalStopResult result = await stopping.ConfigureAwait(false);
                        Assert.AreEqual(overflow ? CommandJournalStopReason.Overflow : CommandJournalStopReason.Clean, result.Reason);
                        Assert.AreEqual(overflow ? followingInputs : 0, result.UnpersistedInputCount);
                        Assert.AreEqual(overflow ? 0 : 1, result.FinalBatchInputCount, "The already-submitted threshold batch is not counted as a final batch.");
                    }
                    finally
                    {
                        stream.BlockFirstBatch?.TrySetResult();
                        await journal.StopAsync(102).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> committed = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, committed.Add, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.HasCount(overflow ? 1 : 2, committed);
                Assert.HasCount(threshold, committed[0].Inputs);
                Assert.AreEqual(101d, committed[0].ClockTime);
                if (!overflow)
                {
                    Assert.HasCount(1, committed[1].Inputs);
                    Assert.AreEqual(0.6f, ((JournalBrakeInput)committed[1].Inputs[0]).Value);
                    Assert.AreEqual(threshold + 1L, committed[1].FirstSequence);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task StopReportsOnlyDurablyAcknowledgedFinalInputsAsync(bool rejectWrite)
        {
            string path = $"final-journal-{Guid.NewGuid():N}.bin";
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, new ManualTimeProvider(), token).ConfigureAwait(false);
                    try
                    {
                        stream.RejectWrites = rejectWrite;
                        journal.Record(BrakeValue(101, 0.4f));
                        journal.CommitAtBoundary(102);
                        Assert.IsEmpty(stream.Attempts, "Neither periodic threshold has been reached.");

                        CommandJournalStopResult result = await journal.StopAsync(102).ConfigureAwait(false);
                        Assert.AreEqual(rejectWrite ? CommandJournalStopReason.WriteFailure : CommandJournalStopReason.Clean, result.Reason);
                        Assert.AreEqual(rejectWrite ? 0 : 1, result.FinalBatchInputCount);
                        Assert.AreEqual(rejectWrite ? 1 : 0, result.UnpersistedInputCount);
                    }
                    finally
                    {
                        await journal.StopAsync(102).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.HasCount(rejectWrite ? 0 : 1, batches);
                if (!rejectWrite)
                {
                    Assert.AreEqual(102d, batches[0].ClockTime);
                    Assert.HasCount(1, batches[0].Inputs);
                    JournalBrakeInput input = Assert.IsInstanceOfType<JournalBrakeInput>(batches[0].Inputs[0]);
                    Assert.AreEqual(101d, input.ClockTime);
                    Assert.AreEqual(0.4f, input.Value);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task InvalidationDuringBoundaryPreparationPreventsAnySubmissionAsync()
        {
            string path = $"periodic-brake-{Guid.NewGuid():N}.bin";
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, time, TestContext.CancellationToken).ConfigureAwait(false);
                    TaskCompletionSource entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    TaskCompletionSource resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    journal.Record(BrakeValue(101, 0.4f));
                    time.Advance(TimeSpan.FromSeconds(10));
                    time.BeforeTimestamp = () =>
                    {
                        entered.SetResult();
                        resume.Task.GetAwaiter().GetResult();
                    };
                    Task boundary = Task.Run(() => journal.CommitAtBoundary(101), TestContext.CancellationToken);
                    try
                    {
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken).ConfigureAwait(false);
                        journal.Invalidate(CommandJournalStopReason.UnsupportedCommand);
                    }
                    finally
                    {
                        resume.SetResult();
                        await boundary.ConfigureAwait(false);
                        await journal.StopAsync(101).ConfigureAwait(false);
                    }

                    CommandJournalStopResult result = await journal.StopAsync(101).ConfigureAwait(false);
                    Assert.AreEqual(CommandJournalStopReason.UnsupportedCommand, result.Reason);
                    Assert.AreEqual(1, result.UnpersistedInputCount);
                    Assert.IsEmpty(stream.Attempts);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task InvalidationDuringBlockedWriteKeepsOnlyAlreadySubmittedBatchAsync(bool finalSubmission)
        {
            string path = $"periodic-brake-{Guid.NewGuid():N}.bin";
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, time, TestContext.CancellationToken).ConfigureAwait(false);
                    stream.BlockFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        journal.Record(BrakeValue(101, 0.4f));
                        Task<CommandJournalStopResult> stopping;
                        if (finalSubmission)
                        {
                            stopping = journal.StopAsync(101);
                            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken))
                            {
                                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                                while (stream.Attempts.IsEmpty)
                                    await Task.Delay(1, timeout.Token).ConfigureAwait(false);
                            }
                        }
                        else
                        {
                            time.Advance(TimeSpan.FromSeconds(10));
                            await PulseUntilAsync(journal, 101, () => !stream.Attempts.IsEmpty).ConfigureAwait(false);
                            journal.Record(BrakeValue(102, 0.6f));
                            stopping = journal.StopAsync(102);
                        }

                        await Task.Run(() => journal.Invalidate(CommandJournalStopReason.UnsupportedCommand), TestContext.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.CancellationToken).ConfigureAwait(false);
                        Assert.IsFalse(stopping.IsCompleted);
                        stream.BlockFirstBatch.SetResult();
                        CommandJournalStopResult result = await stopping.ConfigureAwait(false);
                        Assert.AreEqual(CommandJournalStopReason.UnsupportedCommand, result.Reason);
                        Assert.AreEqual(finalSubmission ? 0 : 1, result.UnpersistedInputCount);
                        Assert.HasCount(1, stream.Attempts);
                    }
                    finally
                    {
                        stream.BlockFirstBatch.TrySetResult();
                        await journal.StopAsync(102).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.HasCount(1, batches);
                Assert.AreEqual(101d, batches[0].ClockTime);
                Assert.HasCount(1, batches[0].Inputs);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task LastRetainedBatchAcrossHandoffIsReadableAndCannotBeExceededAsync(bool rejectDuringRetry)
        {
            const int maxBatches = 1024;
            string rootPath = $"batch-root-{Guid.NewGuid():N}.journal";
            string tipPath = $"batch-tip-{Guid.NewGuid():N}.journal";
            Guid sessionId = Guid.NewGuid();
            CancellationToken token = TestContext.CancellationToken;
            double clock = 100;
            try
            {
                (JournalPredecessor predecessor, RetainedJournalUsage usage) boundary;
                using (ControlledFileStream stream = new ControlledFileStream(rootPath))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), clock, time, token).ConfigureAwait(false);
                    for (int count = 1; count < maxBatches; count++)
                    {
                        time.Advance(TimeSpan.FromSeconds(10));
                        await PulseUntilAsync(journal, ++clock, () => stream.Attempts.Count == count).ConfigureAwait(false);
                    }
                    Assert.AreEqual(CommandJournalStopReason.Clean, (await journal.StopAsync(clock).ConfigureAwait(false)).Reason);
                    boundary = journal.GetDrainedBoundary(clock);
                }

                using (ControlledFileStream stream = new ControlledFileStream(tipPath))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), clock,
                        boundary.predecessor, boundary.usage, time, token).ConfigureAwait(false);
                    time.Advance(TimeSpan.FromSeconds(10));
                    stream.RejectWrites = rejectDuringRetry;
                    await PulseUntilAsync(journal, ++clock, () => stream.Attempts.Count >= (rejectDuringRetry ? 2 : 1)).ConfigureAwait(false);
                    if (rejectDuringRetry)
                    {
                        // The last batch slot remains reserved even after a write failure.
                        journal.Record(BrakeValue(clock, 0.4f));
                        Assert.AreEqual(CommandJournalStopReason.RetentionLimitReached, journal.Failure);
                        stream.RejectWrites = false;
                    }

                    // With no rejected input, shutdown itself must reject a clock-only batch past the cap.
                    CommandJournalStopResult result = await journal.StopAsync(clock + 1).ConfigureAwait(false);
                    Assert.AreEqual(CommandJournalStopReason.RetentionLimitReached, result.Reason);
                    Assert.AreEqual(0, result.UnpersistedInputCount);
                    byte[][] attempts = stream.Attempts.ToArray();
                    Assert.HasCount(rejectDuringRetry ? 3 : 1, attempts);
                    foreach (byte[] retry in attempts.Skip(1))
                        Assert.AreSequenceEqual(attempts[0], retry);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult rootScan = await JournalFile.ScanAsync(rootPath, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(rootScan.IncompleteTail);
                Assert.HasCount(maxBatches - 1, batches);
                JournalScanResult tipScan = await JournalFile.ScanAsync(tipPath, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(tipScan.IncompleteTail);
                Assert.AreEqual(maxBatches - 1L, tipScan.Header.Predecessor.BatchNumber);
                Assert.HasCount(maxBatches, batches);
                Assert.AreEqual(1L, batches[^1].Number, "Persisted batch numbering remains segment-local.");
                Assert.AreEqual(clock, batches[^1].ClockTime);
            }
            finally
            {
                File.Delete(rootPath);
                File.Delete(tipPath);
            }
        }

        [TestMethod]
        public async Task LastRetainedInputAcrossHandoffCanCommitWhileExcessInputIsRejectedAsync()
        {
            const int maxInputs = 16_384;
            string rootPath = $"input-root-{Guid.NewGuid():N}.journal";
            string tipPath = $"input-tip-{Guid.NewGuid():N}.journal";
            Guid sessionId = Guid.NewGuid();
            CancellationToken token = TestContext.CancellationToken;
            double clock = 100;
            try
            {
                (JournalPredecessor predecessor, RetainedJournalUsage usage) boundary;
                using (ControlledFileStream stream = new ControlledFileStream(rootPath))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), clock, time, token).ConfigureAwait(false);
                    // Leave room in the live buffer if the preceding half-batch is still in flight.
                    for (int remaining = maxInputs - 1, batch = 1; remaining > 0; batch++)
                    {
                        int size = Math.Min(remaining, JournalFile.MaxInputsPerBatch / 2);
                        for (int index = 0; index < size; index++)
                            journal.Record(BrakeValue(clock, 0.4f));
                        remaining -= size;
                        time.Advance(TimeSpan.FromSeconds(10));
                        await PulseUntilAsync(journal, ++clock, () => stream.Attempts.Count == batch).ConfigureAwait(false);
                    }
                    Assert.AreEqual(CommandJournalStopReason.Clean, (await journal.StopAsync(clock).ConfigureAwait(false)).Reason);
                    boundary = journal.GetDrainedBoundary(clock);
                }

                using (ControlledFileStream stream = new ControlledFileStream(tipPath))
                {
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), clock,
                        boundary.predecessor, boundary.usage, new ManualTimeProvider(), token).ConfigureAwait(false);
                    stream.BlockFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        journal.Record(BrakeValue(clock, 0.5f));
                        await PulseUntilAsync(journal, ++clock, () => !stream.Attempts.IsEmpty).ConfigureAwait(false);
                        journal.Record(BrakeValue(clock, 0.7f));
                        Assert.AreEqual(CommandJournalStopReason.RetentionLimitReached, journal.Failure);
                    }
                    finally
                    {
                        stream.BlockFirstBatch.TrySetResult();
                        await journal.StopAsync(clock).ConfigureAwait(false);
                    }
                    CommandJournalStopResult result = await journal.StopAsync(clock).ConfigureAwait(false);
                    Assert.AreEqual(CommandJournalStopReason.RetentionLimitReached, result.Reason);
                    Assert.AreEqual(0, result.UnpersistedInputCount);
                    Assert.HasCount(1, stream.Attempts);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                await JournalFile.ScanAsync(rootPath, batches.Add, token).ConfigureAwait(false);
                JournalScanResult tipScan = await JournalFile.ScanAsync(tipPath, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(tipScan.IncompleteTail);
                Assert.AreEqual(maxInputs - 1L, tipScan.Header.Predecessor.InputSequence);
                Assert.AreEqual(maxInputs, batches.Sum(batch => batch.Inputs.Length));
                Assert.HasCount(1, batches[^1].Inputs);
                Assert.AreEqual(1L, batches[^1].FirstSequence, "Persisted input numbering remains segment-local.");
                Assert.AreEqual(0.5f, Assert.IsInstanceOfType<JournalBrakeInput>(batches[^1].Inputs[0]).Value);
            }
            finally
            {
                File.Delete(rootPath);
                File.Delete(tipPath);
            }
        }

        [TestMethod]
        public async Task RetentionHeadroomCountsFrozenAndPendingClockOnlyBatchesAsync()
        {
            const int warningBatchCount = 896;
            string path = $"batch-headroom-{Guid.NewGuid():N}.journal";
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    RetainedJournalUsage priorUsage = RetainedJournalUsage.Empty with { BatchCount = warningBatchCount - 2 };
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100,
                        null, priorUsage, time, TestContext.CancellationToken).ConfigureAwait(false);
                    stream.BlockFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        Assert.IsFalse(journal.HasLowRetentionHeadroom(101));
                        time.Advance(TimeSpan.FromSeconds(10));
                        await PulseUntilAsync(journal, 101, () => !stream.Attempts.IsEmpty).ConfigureAwait(false);
                        Assert.IsFalse(journal.HasLowRetentionHeadroom(101), "The frozen clock must not reserve a second batch.");
                        Assert.IsTrue(journal.HasLowRetentionHeadroom(102), "A newer clock-only boundary reaches the warning threshold.");
                        Assert.HasCount(1, stream.Attempts, "Checking headroom must not submit a write.");
                    }
                    finally
                    {
                        stream.BlockFirstBatch.TrySetResult();
                        await journal.StopAsync(102).ConfigureAwait(false);
                    }
                    Assert.AreEqual(CommandJournalStopReason.Clean, (await journal.StopAsync(102).ConfigureAwait(false)).Reason);
                    Assert.HasCount(2, stream.Attempts);
                    Assert.IsFalse(journal.HasLowRetentionHeadroom(102));
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RetentionHeadroomCountsFrozenAndPendingEntriesAsync(bool recordsSteps)
        {
            const int warningInputCount = 14_336;
            string path = $"entry-headroom-{Guid.NewGuid():N}.journal";
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    RetainedJournalUsage priorUsage = RetainedJournalUsage.Empty with { InputCount = warningInputCount - 2 };
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100,
                        null, priorUsage, recordsSteps, false, time, TestContext.CancellationToken).ConfigureAwait(false);
                    stream.BlockFirstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        if (recordsSteps)
                            journal.RecordStep(1);
                        else
                            journal.Record(BrakeValue(100, 0.4f));
                        time.Advance(TimeSpan.FromSeconds(10));
                        await PulseUntilAsync(journal, 101, () => !stream.Attempts.IsEmpty).ConfigureAwait(false);
                        Assert.IsFalse(journal.HasLowRetentionHeadroom(102), "One entry is still below the warning threshold.");

                        if (recordsSteps)
                            journal.RecordStep(1);
                        else
                            journal.Record(BrakeValue(101, 0.5f));
                        Assert.AreEqual(!recordsSteps, journal.HasLowRetentionHeadroom(102), "Only legacy recording has an input-budget warning.");
                        Assert.IsNull(journal.Failure);
                    }
                    finally
                    {
                        stream.BlockFirstBatch.TrySetResult();
                        await journal.StopAsync(102).ConfigureAwait(false);
                    }
                    Assert.AreEqual(CommandJournalStopReason.Clean, (await journal.StopAsync(102).ConfigureAwait(false)).Reason);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task HeaderOnlySegmentsConsumeRetainedPairBudgetAsync(bool recordsSteps)
        {
            const int maxPairs = 16;
            const int warningPairCount = 14;
            CancellationToken token = TestContext.CancellationToken;
            Guid sessionId = Guid.NewGuid();
            string[] paths = Enumerable.Range(0, maxPairs + 1).Select(_ => $"segment-{Guid.NewGuid():N}.journal").ToArray();
            try
            {
                (JournalPredecessor predecessor, RetainedJournalUsage usage) boundary = (null, RetainedJournalUsage.Empty);
                for (int index = 0; index < maxPairs; index++)
                {
                    using (ControlledFileStream stream = new ControlledFileStream(paths[index]))
                    {
                        PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), 100,
                            boundary.predecessor, boundary.usage, recordsSteps, false, new ManualTimeProvider(), token).ConfigureAwait(false);
                        Assert.AreEqual(index < maxPairs - 1, journal.CanAddRetainedPair);
                        Assert.AreEqual(index + 1 >= warningPairCount, journal.HasLowRetentionHeadroom(100));
                        Assert.AreEqual(CommandJournalStopReason.Clean, (await journal.StopAsync(100).ConfigureAwait(false)).Reason);
                        boundary = journal.GetDrainedBoundary(100);
                    }
                }
                using (ControlledFileStream stream = new ControlledFileStream(paths[^1]))
                {
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => PeriodicCommandJournal.StartAsync(stream, sessionId, Guid.NewGuid(), 100,
                        boundary.predecessor, boundary.usage, recordsSteps, false, new ManualTimeProvider(), token)).ConfigureAwait(false);
                    Assert.AreEqual(0L, stream.Length);
                }
            }
            finally
            {
                foreach (string path in paths)
                    File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ShortPolicyRotatesOnNextCommitAfterInputOrAgeBoundaryAsync(bool quiet)
        {
            DirectoryInfo folder = Directory.CreateTempSubdirectory("fts-short-rollover-");
            string path = Path.Combine(folder.FullName, "0001.journal");
            string successor = JournalFile.ContinuationPath(path, 1);
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, 32, time, token).ConfigureAwait(false);
                    int rootInputs = quiet ? 0 : 20;
                    for (int input = 0; input < rootInputs; input++)
                        await writer.AppendAsync(100, [BrakeValue(100, 0.4f)], [], [0], token).ConfigureAwait(false);
                    if (quiet)
                    {
                        await writer.AppendAsync(100, [], [0], [], token).ConfigureAwait(false);
                        time.Advance(TimeSpan.FromSeconds(29));
                        Assert.IsFalse(writer.DevelopmentRolloverDue(0));
                        time.Advance(TimeSpan.FromSeconds(1));
                    }
                    Assert.IsTrue(writer.DevelopmentRolloverDue(0));
                    Assert.IsFalse(File.Exists(successor));
                    DirectoryInfo obstacle = Directory.CreateDirectory(successor);
                    await Assert.ThrowsAsync<IOException>(() => writer.AppendAsync(100, [BrakeValue(100, 0.5f)], [], [0], token)).ConfigureAwait(false);
                    obstacle.Delete();
                    await writer.RetryPendingAsync(token).ConfigureAwait(false);
                    Assert.IsTrue(File.Exists(successor));
                    Assert.IsFalse(writer.DevelopmentRolloverDue(0));
                }

                JournalScanResult scan = await JournalFile.ScanAsync(path, _ => { }, token).ConfigureAwait(false);
                Assert.HasCount(2, scan.Files);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => JournalFile.ScanUntilAsync(path,
                    (_, _, _, _) => ValueTask.FromResult(true), 1, token)).ConfigureAwait(false);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false, 2, 32)]
        [DataRow(true, 0, 20)]
        [DataRow(true, 2, 1)]
        public async Task RecorderUsesLaunchRolloverPolicyAsync(bool shortRollover, int advanceClockBeforeBatch, int rootBatches)
        {
            DirectoryInfo folder = Directory.CreateTempSubdirectory("fts-launch-rollover-");
            string path = Path.Combine(folder.FullName, "0001.journal");
            string continuation = JournalFile.ContinuationPath(path, 1);
            DateTime staleRootWriteTime = DateTime.UtcNow.AddHours(-1);
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (ControlledFileStream stream = new ControlledFileStream(path))
                {
                    ManualTimeProvider time = new ManualTimeProvider();
                    PeriodicCommandJournal journal = await PeriodicCommandJournal.StartAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100,
                        null, RetainedJournalUsage.Empty, true, shortRollover, time, token).ConfigureAwait(false);
                    try
                    {
                        for (int batch = 1; batch <= rootBatches + 1; batch++)
                        {
                            if (batch == advanceClockBeforeBatch)
                                time.Advance(TimeSpan.FromSeconds(30));
                            Task<bool> marker = journal.RecordSaveMarkerUntilDurable(new JournalSaveMarker(100, Guid.NewGuid()));
                            await PulseUntilAsync(journal, 100, () => marker.IsCompleted).ConfigureAwait(false);
                            Assert.IsTrue(await marker.ConfigureAwait(false));
                            Assert.AreEqual(batch > rootBatches, File.Exists(continuation), $"Unexpected file split at batch {batch}.");
                            if (batch == rootBatches)
                                File.SetLastWriteTimeUtc(stream.SafeFileHandle, staleRootWriteTime);
                        }
                        Assert.IsTrue(File.GetLastWriteTimeUtc(stream.SafeFileHandle) > staleRootWriteTime,
                            "A committed continuation must refresh the advisory root timestamp.");
                    }
                    finally
                    {
                        await journal.StopAsync(100).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        private async Task PulseUntilAsync(PeriodicCommandJournal journal, double clock, Func<bool> reached)
        {
            using (CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                while (!reached())
                {
                    journal.CommitAtBoundary(clock);
                    await Task.Delay(1, timeout.Token).ConfigureAwait(false);
                }
            }
        }

        private static JournalBrakeInput BrakeValue(double clock, float value) => new JournalBrakeInput(clock, JournalBrakeInputKind.SetValue, value, false);

        private sealed class ManualTimeProvider : TimeProvider
        {
            private long timestamp;

            public override long TimestampFrequency => TimeSpan.TicksPerSecond;
            internal Action BeforeTimestamp { get; set; }

            public override long GetTimestamp()
            {
                BeforeTimestamp?.Invoke();
                return timestamp;
            }

            internal void Advance(TimeSpan elapsed) => timestamp += elapsed.Ticks;
        }

        private sealed class ControlledFileStream : FileStream
        {
            private bool headerWritten;

            internal bool RejectWrites { get; set; }
            internal TaskCompletionSource BlockFirstBatch { get; set; }
            internal ConcurrentQueue<byte[]> Attempts { get; } = new ConcurrentQueue<byte[]>();

            internal ControlledFileStream(string path)
                : base(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous)
            {
            }

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
            {
                if (headerWritten)
                {
                    bool rejectWrite = RejectWrites;
                    Attempts.Enqueue(buffer.ToArray());
                    if (rejectWrite)
                        throw new IOException("Simulated write rejection.");
                    if (BlockFirstBatch != null && Attempts.Count == 1)
                        await BlockFirstBatch.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                }
                await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
                headerWritten = true;
            }
        }

        public TestContext TestContext { get; set; }
    }
}