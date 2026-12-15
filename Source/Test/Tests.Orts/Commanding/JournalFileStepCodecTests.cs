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
                Assert.HasCount(1, batches);
                JournalBatch batch = batches[0];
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