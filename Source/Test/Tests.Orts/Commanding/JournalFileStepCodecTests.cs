using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class JournalFileStepCodecTests
    {
        private const int FramePrefixBytes = 2 * sizeof(int);
        private const int BatchHeaderBytes = 2 * sizeof(long) + sizeof(double) + sizeof(int);

        public TestContext TestContext { get; set; }

        private static readonly int[] expected = new int[] { 0 };

        [TestMethod]
        public async Task ContinuationCollisionPreservesDestinationAndCanRetryPendingCommitAsync()
        {
            DirectoryInfo folder = Directory.CreateTempSubdirectory("fts-rollover-collision-");
            string path = Path.Combine(folder.FullName, "0001.journal");
            string continuation = JournalFile.ContinuationPath(path, 1);
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, 1, token).ConfigureAwait(false);
                    await writer.AppendAsync(100, [new JournalThrottlePercentInput(100, 10)], [0], [1], token).ConfigureAwait(false);
                    await File.WriteAllTextAsync(continuation, "collision", token).ConfigureAwait(false);

                    await Assert.ThrowsAsync<IOException>(() => writer.AppendAsync(100, [new JournalThrottlePercentInput(100, 20)], [0], [1], token)).ConfigureAwait(false);
                    Assert.AreEqual("collision", await File.ReadAllTextAsync(continuation, token).ConfigureAwait(false));
                    Assert.IsEmpty(Directory.GetFiles(folder.FullName, "*.tmp"));

                    File.Delete(continuation);
                    await writer.RetryPendingAsync(token).ConfigureAwait(false);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.HasCount(2, scan.Files);
                Assert.HasCount(2, batches);
                Assert.AreEqual(2L, batches[1].FirstSequence);
                Assert.AreEqual(20f, ((JournalThrottlePercentInput)batches[1].Inputs[0]).Percent);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task RolloverPreservesFrameOrderAndDoesNotSkipAGapAsync()
        {
            DirectoryInfo folder = Directory.CreateTempSubdirectory("fts-rollover-");
            string path = Path.Combine(folder.FullName, "0001.journal");
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, 2, token).ConfigureAwait(false);
                    for (int batch = 1; batch <= 5; batch++)
                    {
                        await writer.AppendAsync(100, [new JournalThrottlePercentInput(100, batch)], [0], [1], token).ConfigureAwait(false);
                    }
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.HasCount(3, scan.Files);
                Assert.HasCount(5, batches);
                for (int index = 0; index < batches.Count; index++)
                {
                    JournalBatch batch = batches[index];
                    Assert.AreEqual(index + 1L, batch.Number);
                    Assert.AreEqual(index + 1L, batch.FirstSequence);
                    Assert.AreEqual(0d, batch.Steps[0]);
                    Assert.AreEqual(1, batch.InputStepPositions[0]);
                    Assert.AreEqual(index + 1f, ((JournalThrottlePercentInput)batch.Inputs[0]).Percent);
                }

                File.Delete(JournalFile.ContinuationPath(path, 1));
                JournalScanResult early = await JournalFile.ScanUntilAsync(path, batch => batch.Number != 2, token).ConfigureAwait(false);
                Assert.HasCount(1, early.Files, "An exact endpoint before the gap is still valid.");
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => JournalFile.ScanAsync(path, _ => { }, token)).ConfigureAwait(false);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task SplitClockTimelineAndMarkerSurviveRolloverAsync()
        {
            DirectoryInfo folder = Directory.CreateTempSubdirectory("fts-split-clock-");
            string path = Path.Combine(folder.FullName, "session.journal");
            CancellationToken token = TestContext.CancellationToken;
            Guid checkpoint = Guid.NewGuid();
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, 1, null, 10, token).ConfigureAwait(false);
                    await writer.AppendAsync(11, [new RouteClockShiftInput(101) { AfterClock = 20 }, new JournalThrottlePercentInput(20, 30)], [1], [1, 1], token).ConfigureAwait(false);
                    await writer.AppendAsync(14, [new JournalSaveMarker(22, checkpoint), new RouteClockShiftInput(22) { AfterClock = 200 }], [2, 1], [1, 1], token).ConfigureAwait(false);
                }

                ReadOnlyMemory<byte> markerFrame = default;
                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanUntilAsync(path, (batch, previousClock, recordsSteps, _) =>
                {
                    Assert.IsTrue(batch.SplitTimeline);
                    Assert.AreEqual(batch.Number == 1 ? 10d : 11d, previousClock);
                    if (batch.Number == 2)
                        markerFrame = JournalFile.EncodeMarkerBatch(batch, 0, previousClock, batch.StartRouteClock, recordsSteps);
                    batches.Add(batch);
                    return ValueTask.FromResult(true);
                }, int.MaxValue, token).ConfigureAwait(false);

                Assert.HasCount(2, scan.Files);
                Assert.HasCount(2, batches);
                Assert.AreEqual(100d, scan.Header.ClockTime);
                Assert.AreEqual<double?>(10d, scan.Header.JournalTime);
                Assert.AreEqual(11d, scan.LastBatchStartClock);
                Assert.AreEqual(20d, scan.LastBatchStartRouteClock);
                Assert.AreEqual(100d, batches[0].StartRouteClock);
                Assert.AreEqual(20d, batches[0].EndRouteClock);
                Assert.AreEqual(201d, batches[1].EndRouteClock);
                Assert.AreEqual(14d, batches[1].ClockTime);

                using (FileStream spool = new FileStream(Path.Combine(folder.FullName, "marker.spool"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    await spool.WriteAsync(markerFrame, token).ConfigureAwait(false);
                    spool.Position = 0;
                    JournalBatch markerBatch = await JournalFile.ReadPlaybackBatchAsync(spool, new byte[JournalFile.PlaybackFrameBufferSize],
                        scan.LastBatchStartClock, scan.LastBatchStartRouteClock, scan.RecordsSteps, token).ConfigureAwait(false);
                    Assert.HasCount(1, markerBatch.Steps);
                    Assert.HasCount(1, markerBatch.Inputs);
                    Assert.AreEqual(checkpoint, ((JournalSaveMarker)markerBatch.Inputs[0]).CheckpointId);
                    Assert.AreEqual(13d, markerBatch.ClockTime);
                    Assert.AreEqual(22d, markerBatch.EndRouteClock);
                }
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task RejectsClockShiftsOutsideSplitModeAndWrongSplitInputClocksAsync()
        {
            string path = Path.GetTempFileName();
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                RouteClockShiftInput shift = new RouteClockShiftInput(100) { AfterClock = 200 };
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, token).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [shift], [], [0], token)).ConfigureAwait(false);
                    stream.SetLength(0);
                    stream.Position = 0;

                    writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, int.MaxValue, null, 10, token).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(10, [shift, new JournalThrottlePercentInput(100, 30)], [], [0, 0], token)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(11, [shift], [], [0], token)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(10, [new RouteClockShiftInput(100) { AfterClock = double.NaN }], [], [0], token)).ConfigureAwait(false);
                    await writer.AppendAsync(10, [shift, new JournalThrottlePercentInput(200, 30)], [], [0, 0], token).ConfigureAwait(false);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.HasCount(1, batches);
                Assert.AreEqual(200d, batches[0].EndRouteClock);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task UnpublishedContinuationLeavesPreviousCommitReadableAsync()
        {
            DirectoryInfo folder = Directory.CreateTempSubdirectory("fts-rollover-publish-");
            string path = Path.Combine(folder.FullName, "0001.journal");
            string successor = JournalFile.ContinuationPath(path, 1);
            CancellationToken token = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, 2, token).ConfigureAwait(false);
                    await writer.AppendAsync(101, [], [1], [], token).ConfigureAwait(false);
                    await writer.AppendAsync(102, [], [1], [], token).ConfigureAwait(false);
                    DirectoryInfo obstacle = Directory.CreateDirectory(successor);
                    await Assert.ThrowsAsync<IOException>(() => writer.AppendAsync(103, [], [1], [], token)).ConfigureAwait(false);
                    obstacle.Delete();
                    Assert.IsTrue(writer.HasPendingBatch);
                }
                await File.WriteAllBytesAsync(successor + ".interrupted.tmp", [1, 2, 3], token).ConfigureAwait(false);
                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, token).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.HasCount(1, scan.Files);
                Assert.HasCount(2, batches);
                Assert.AreEqual(102d, batches[^1].ClockTime);
            }
            finally
            {
                folder.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task EmptyJournalHeaderDistinguishesFormatsAsync(bool recordsSteps)
        {
            string path = Path.GetTempFileName();
            CancellationToken cancellationToken = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, recordsSteps, cancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(recordsSteps, writer.RecordsSteps);
                }

                byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                int storedLength = BinaryPrimitives.ReadInt32LittleEndian(bytes);
                Assert.AreEqual(recordsSteps, storedLength < 0, "Older readers reject a negative header length.");
                Assert.AreEqual(bytes.Length - FramePrefixBytes - SHA256.HashSizeInBytes, recordsSteps ? ~storedLength : storedLength);

                JournalScanResult scan = await JournalFile.ScanAsync(path, _ => Assert.Fail("An empty journal has no batches."), cancellationToken).ConfigureAwait(false);
                Assert.AreEqual(recordsSteps, scan.RecordsSteps);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.AreEqual(bytes.LongLength, scan.ValidLength);

                if (recordsSteps)
                {
                    BinaryPrimitives.WriteInt32LittleEndian(bytes, ~storedLength);
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(sizeof(int)), storedLength);
                    await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);
                    InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => JournalFile.ScanAsync(path, _ => { }, cancellationToken)).ConfigureAwait(false);
                    Assert.Contains("checksum", failure.Message);
                }
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task StepBatchesRoundTripAcrossAnInterruptedTailAsync()
        {
            string path = Path.GetTempFileName();
            CancellationToken cancellationToken = TestContext.CancellationToken;
            try
            {
                double[] steps = [0.25, 0, 0.5];
                int[] positions = [0, 1, 2, 2, 3];
                double[] inputClocks = [100, 100.25, 100.25, 100.25, 100.75];
                float[] percents = [10, 20, 30, 40, 50];
                IJournalInput[] inputs = new IJournalInput[positions.Length];
                for (int index = 0; index < inputs.Length; index++)
                    inputs[index] = new JournalThrottlePercentInput(inputClocks[index], percents[index]);

                double[] durationOnly = new double[JournalFile.MaxStepsPerBatch];
                durationOnly[^1] = 0.125;
                long endpoint;
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, cancellationToken).ConfigureAwait(false);
                    await writer.AppendAsync(100.75, inputs, steps, positions, cancellationToken).ConfigureAwait(false);
                    await writer.AppendAsync(100.875, [], durationOnly, [], cancellationToken).ConfigureAwait(false);
                    endpoint = stream.Length;
                    await writer.AppendAsync(101, [], [0.125], [], cancellationToken).ConfigureAwait(false);
                    stream.SetLength(stream.Length - 1);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, cancellationToken).ConfigureAwait(false);
                Assert.IsTrue(scan.RecordsSteps);
                Assert.IsTrue(scan.IncompleteTail);
                Assert.AreEqual(endpoint, scan.ValidLength);
                Assert.HasCount(2, batches);
                Assert.AreSequenceEqual(steps, batches[0].Steps);
                Assert.AreSequenceEqual(positions, batches[0].InputStepPositions);
                Assert.HasCount(inputClocks.Length, batches[0].Inputs);
                for (int index = 0; index < inputClocks.Length; index++)
                {
                    JournalThrottlePercentInput input = (JournalThrottlePercentInput)batches[0].Inputs[index];
                    Assert.AreEqual(inputClocks[index], input.ClockTime);
                    Assert.AreEqual(percents[index], input.Percent);
                }
                Assert.AreEqual(6L, batches[1].FirstSequence);
                Assert.AreEqual(100.875, batches[1].ClockTime);
                Assert.AreSequenceEqual(durationOnly, batches[1].Steps);
                Assert.IsEmpty(batches[1].InputStepPositions);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task RejectsInvalidStepTimelinesWithoutWritingAsync()
        {
            string path = Path.GetTempFileName();
            CancellationToken cancellationToken = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, cancellationToken).ConfigureAwait(false);
                    long headerEnd = stream.Length;
                    IJournalInput input = new JournalThrottlePercentInput(100, 10);
                    foreach (double invalidDuration in new double[] { -1, double.NaN, double.PositiveInfinity })
                    {
                        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [], [invalidDuration], [], cancellationToken)).ConfigureAwait(false);
                    }
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [], new double[JournalFile.MaxStepsPerBatch + 1], [], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(Math.BitIncrement(101), [], [1], [], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [input], [], [], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [input], [0], [-1], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [input], [0], [2], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(100, [input, input], [0], [1, 0], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(101, [input], [1], [1], cancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => writer.AppendAsync(101, [], cancellationToken)).ConfigureAwait(false);
                    Assert.AreEqual(headerEnd, stream.Length);
                    Assert.IsFalse(writer.HasPendingBatch);
                    await writer.AppendAsync(100, [input], [], [0], cancellationToken).ConfigureAwait(false);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                await JournalFile.ScanAsync(path, batches.Add, cancellationToken).ConfigureAwait(false);
                Assert.HasCount(1, batches);
                JournalBatch batch = batches[0];
                Assert.AreEqual(1L, batch.Number);
                Assert.AreEqual(1L, batch.FirstSequence);
                Assert.AreSequenceEqual(expected, batch.InputStepPositions);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task ScanRejectsPositionWithWrongInputClockEvenWithValidChecksumAsync()
        {
            string path = Path.GetTempFileName();
            CancellationToken cancellationToken = TestContext.CancellationToken;
            try
            {
                int frameStart;
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, null, true, cancellationToken).ConfigureAwait(false);
                    frameStart = checked((int)stream.Position);
                    await writer.AppendAsync(101, [new JournalThrottlePercentInput(100, 10)], [1], [0], cancellationToken).ConfigureAwait(false);
                }

                byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                int payloadStart = frameStart + FramePrefixBytes;
                int firstPositionOffset = payloadStart + BatchHeaderBytes + sizeof(int) + sizeof(double);
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(firstPositionOffset), 1);
                _ = SHA256.HashData(bytes.AsSpan(payloadStart, bytes.Length - payloadStart - SHA256.HashSizeInBytes), bytes.AsSpan(^SHA256.HashSizeInBytes));
                await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);

                InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    JournalFile.ScanAsync(path, _ => Assert.Fail("A batch with a mismatched input clock must not reach the visitor."), cancellationToken)).ConfigureAwait(false);
                Assert.Contains("input clock", failure.Message);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task LegacyBatchHasNoStepMetadataAsync()
        {
            string path = Path.GetTempFileName();
            CancellationToken cancellationToken = TestContext.CancellationToken;
            try
            {
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, cancellationToken).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => writer.AppendAsync(101, [], [1], [], cancellationToken)).ConfigureAwait(false);
                    await writer.AppendAsync(101, [new JournalThrottlePercentInput(100.25, 10)], cancellationToken).ConfigureAwait(false);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, cancellationToken).ConfigureAwait(false);
                Assert.IsFalse(scan.RecordsSteps);
                Assert.IsNull(scan.Header.JournalTime);
                Assert.HasCount(1, batches);
                JournalBatch batch = batches[0];
                Assert.IsFalse(batch.SplitTimeline);
                Assert.AreEqual(100d, batch.StartRouteClock);
                Assert.AreEqual(batch.ClockTime, batch.EndRouteClock);
                Assert.AreEqual(100.25, batch.Inputs[0].ClockTime);
                Assert.IsEmpty(batch.Steps);
                Assert.IsEmpty(batch.InputStepPositions);
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static FileStream OpenWriter(string path) => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous);
    }
}