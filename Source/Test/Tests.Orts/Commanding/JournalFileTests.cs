using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class JournalFileTests
    {
        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ScanRecoversTwoBatchesWithAnInterruptedThirdAsync(bool partialPrefix)
        {
            string path = Path.GetTempFileName();
            try
            {
                Guid sessionId = Guid.NewGuid();
                Guid baselineId = Guid.NewGuid();
                JournalBrakeInput start = new JournalBrakeInput(101, JournalBrakeInputKind.StartIncrease, null, false);
                JournalThrottlePercentInput throttle = new JournalThrottlePercentInput(101, 32.5f);
                JournalBrakeInput stop = new JournalBrakeInput(101, JournalBrakeInputKind.StopIncrease, null, false);
                long headerEnd;
                long endpoint;
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, sessionId, baselineId, 100, CancellationToken.None).ConfigureAwait(false);
                    headerEnd = stream.Length;
                    await writer.AppendAsync(105, [start, throttle, stop], CancellationToken.None).ConfigureAwait(false);
                    await writer.AppendAsync(110, Array.Empty<JournalBrakeInput>(), CancellationToken.None).ConfigureAwait(false);
                    endpoint = stream.Length;
                    await writer.AppendAsync(115, [new JournalBrakeInput(110, JournalBrakeInputKind.StopIncrease, null, false)], CancellationToken.None).ConfigureAwait(false);
                    stream.SetLength(partialPrefix ? endpoint + 3 : stream.Length - 1);
                }

                byte[] original = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                const int framePrefixBytes = 2 * sizeof(int);
                const int batchHeaderBytes = 2 * sizeof(long) + sizeof(double) + sizeof(int);
                int inputOffset = checked((int)headerEnd) + framePrefixBytes + batchHeaderBytes;
                int storedLength = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(inputOffset));
                Assert.IsLessThan(-1, storedLength);
                Assert.AreEqual((byte)1, original[inputOffset + sizeof(int)]);
                JournalBrakeInput firstInput = null;
                int consumed = MemoryPackSerializer.Deserialize(original.AsSpan(inputOffset + sizeof(int) + 1, -storedLength - 1), ref firstInput);
                Assert.AreEqual(-storedLength - 1, consumed);
                SnapshotAssert.AreEquivalent(start, firstInput);

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult recovered = await JournalFile.ScanAsync(path, batches.Add, TestContext.CancellationToken).ConfigureAwait(false);

                Assert.IsTrue(recovered.IncompleteTail);
                Assert.AreEqual(endpoint, recovered.ValidLength);
                Assert.AreEqual(sessionId, recovered.Header.SessionId);
                Assert.AreEqual(baselineId, recovered.Header.BaselineId);
                Assert.HasCount(2, batches);
                Assert.AreEqual(1L, batches[0].FirstSequence);
                Assert.HasCount(3, batches[0].Inputs);
                JournalBrakeInput decodedStart = (JournalBrakeInput)batches[0].Inputs[0];
                Assert.AreEqual(JournalBrakeInputKind.StartIncrease, decodedStart.Kind);
                Assert.IsNull(decodedStart.Value);
                JournalThrottlePercentInput decodedThrottle = (JournalThrottlePercentInput)batches[0].Inputs[1];
                Assert.AreEqual(101d, decodedThrottle.ClockTime);
                Assert.AreEqual(32.5f, decodedThrottle.Percent);
                Assert.AreEqual(JournalBrakeInputKind.StopIncrease, ((JournalBrakeInput)batches[0].Inputs[2]).Kind);
                Assert.AreEqual(2L, batches[1].Number);
                Assert.AreEqual(4L, batches[1].FirstSequence);
                Assert.AreEqual(110d, batches[1].ClockTime);
                Assert.IsEmpty(batches[1].Inputs);
                Assert.AreSequenceEqual(original, await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task ScanRejectsCompleteCorruptBatchAsync(bool corruptLength)
        {
            string path = Path.GetTempFileName();
            try
            {
                long secondFrame;
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 0, CancellationToken.None).ConfigureAwait(false);
                    await writer.AppendAsync(1, Array.Empty<JournalBrakeInput>(), CancellationToken.None).ConfigureAwait(false);
                    secondFrame = stream.Length;
                    await writer.AppendAsync(2, Array.Empty<JournalBrakeInput>(), CancellationToken.None).ConfigureAwait(false);
                }

                byte[] bytes = await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false);
                bytes[corruptLength ? (int)secondFrame : bytes.Length - 1] ^= 0x40;
                await File.WriteAllBytesAsync(path, bytes, TestContext.CancellationToken).ConfigureAwait(false);
                List<JournalBatch> staged = new List<JournalBatch>();

                InvalidDataException failure = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
                    JournalFile.ScanAsync(path, staged.Add, CancellationToken.None)).ConfigureAwait(false);
                Assert.Contains(corruptLength ? "length" : "checksum", failure.Message);
                Assert.HasCount(1, staged, "A damaged complete batch must never reach the visitor.");
                Assert.AreSequenceEqual(bytes, await File.ReadAllBytesAsync(path, TestContext.CancellationToken).ConfigureAwait(false));
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task RetryAfterWriteOrFlushFailureDoesNotDuplicateOrChangeInputsAsync(bool partialWrite)
        {
            string path = Path.GetTempFileName();
            try
            {
                using (InterruptedFileStream stream = new InterruptedFileStream(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, CancellationToken.None).ConfigureAwait(false);
                    await writer.AppendAsync(105, [new JournalBrakeInput(104, JournalBrakeInputKind.StartDecrease, 0, true)], CancellationToken.None).ConfigureAwait(false);
                    long firstEnd = stream.Length;
                    JournalBrakeInput[] inputs = [new JournalBrakeInput(105, JournalBrakeInputKind.SetValue, 0.35f, false)];
                    stream.InterruptNextWrite = partialWrite;
                    stream.FailNextFlush = !partialWrite;
                    await Assert.ThrowsExactlyAsync<IOException>(() => writer.AppendAsync(110, inputs, CancellationToken.None)).ConfigureAwait(false);
                    long unacknowledgedEnd = stream.Length;
                    Assert.IsGreaterThan(firstEnd, unacknowledgedEnd, "A failed attempt can leave bytes on disk.");
                    inputs[0] = new JournalBrakeInput(105, JournalBrakeInputKind.SetValue, 0.75f, false);
                    await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => writer.AppendAsync(110, inputs, CancellationToken.None)).ConfigureAwait(false);

                    await writer.RetryPendingAsync(CancellationToken.None).ConfigureAwait(false);
                    if (partialWrite)
                        Assert.IsGreaterThan(unacknowledgedEnd, stream.Length);
                    else
                        Assert.AreEqual(unacknowledgedEnd, stream.Length);
                    await writer.AppendAsync(110, [new JournalBrakeInput(110, JournalBrakeInputKind.StopDecrease, null, false)], CancellationToken.None).ConfigureAwait(false);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, CancellationToken.None).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.HasCount(3, batches);
                Assert.IsTrue(((JournalBrakeInput)batches[0].Inputs[0]).ToZero);
                Assert.AreEqual(2L, batches[1].Number);
                Assert.AreEqual(2L, batches[1].FirstSequence);
                Assert.HasCount(1, batches[1].Inputs);
                Assert.AreEqual(105d, batches[1].Inputs[0].ClockTime, "An input at the previous horizon belongs to the later batch.");
                Assert.AreEqual(0.35f, ((JournalBrakeInput)batches[1].Inputs[0]).Value);
                Assert.AreEqual(3L, batches[2].FirstSequence);
                Assert.AreEqual(JournalBrakeInputKind.StopDecrease, ((JournalBrakeInput)batches[2].Inputs[0]).Kind);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [TestMethod]
        public async Task InvalidBatchesDoNotConsumeSequenceOrWriteBytesAsync()
        {
            string path = Path.GetTempFileName();
            try
            {
                using (FileStream stream = OpenWriter(path))
                {
                    JournalFile writer = await JournalFile.CreateAsync(stream, Guid.NewGuid(), Guid.NewGuid(), 100, TestContext.CancellationToken).ConfigureAwait(false);
                    long headerEnd = stream.Length;
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(110, new JournalBrakeInput[JournalFile.MaxInputsPerBatch + 1], TestContext.CancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(110, [new JournalBrakeInput(111, JournalBrakeInputKind.StopIncrease, null, false)], TestContext.CancellationToken)).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => writer.AppendAsync(99, Array.Empty<JournalBrakeInput>(), TestContext.CancellationToken)).ConfigureAwait(false);
                    Assert.AreEqual(headerEnd, stream.Length);
                    await writer.AppendAsync(110, [new JournalBrakeInput(110, JournalBrakeInputKind.SetValue, 0.4f, false)], TestContext.CancellationToken).ConfigureAwait(false);
                }

                List<JournalBatch> batches = new List<JournalBatch>();
                JournalScanResult scan = await JournalFile.ScanAsync(path, batches.Add, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.IsFalse(scan.IncompleteTail);
                Assert.HasCount(1, batches);
                Assert.AreEqual(1L, batches[0].FirstSequence);
                Assert.AreEqual(0.4f, ((JournalBrakeInput)batches[0].Inputs[0]).Value);
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static FileStream OpenWriter(string path) => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous);

        private sealed class InterruptedFileStream : FileStream
        {
            internal bool InterruptNextWrite { get; set; }
            internal bool FailNextFlush { get; set; }

            internal InterruptedFileStream(string path)
                : base(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.Asynchronous)
            {
            }

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
            {
                if (!InterruptNextWrite)
                {
                    await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
                    return;
                }
                InterruptNextWrite = false;
                await base.WriteAsync(buffer[..(buffer.Length / 2)], cancellationToken).ConfigureAwait(false);
                await FlushAsync(cancellationToken).ConfigureAwait(false);
                throw new IOException("Simulated interruption during the batch write.");
            }

            public override void Flush(bool flushToDisk)
            {
                base.Flush(flushToDisk);
                if (flushToDisk && FailNextFlush)
                {
                    FailNextFlush = false;
                    throw new IOException("Simulated loss of the durable flush acknowledgement.");
                }
            }
        }

        public TestContext TestContext { get; set; }
    }
}