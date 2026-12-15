using System;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public class JournalFingerprintCodecTests
    {
        [TestMethod]
        public void SignalCheckpointReserializesOriginalFingerprintBytes()
        {
            byte[] original = Convert.FromHexString("042404040420000000A50000000000000000000000000000000000000000000000000000000000005A000000000000000007000000");
            JournalSignalCheckpoint checkpoint = MemoryPackSerializer.Deserialize<JournalSignalCheckpoint>(original);

            Assert.AreSequenceEqual(original, MemoryPackSerializer.Serialize(checkpoint));
        }

        // Payloads emitted by the original byte[] members, before switching to immutable arrays.
        [TestMethod]
        [DataRow((byte)19, "060804020401240000000000005940000000000000030000000120000000A50000000000000000000000000000000000000000000000000000000000005A")]
        [DataRow((byte)21, "0608040104042400000000000059400000000001030000000500000020000000A50000000000000000000000000000000000000000000000000000000000005A")]
        public void JournalInputReserializesOriginalFingerprintBytes(byte tag, string hex)
        {
            byte[] original = Convert.FromHexString(hex);
            IJournalInput input = JournalPayloadCodec.DecodeInput((JournalInputKind)tag, original);
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);

            Assert.AreEqual(tag, (byte)kind);
            Assert.AreSequenceEqual(original, payload);
        }

        [TestMethod]
        [DataRow("04", "FFFFFFFF", null)]
        [DataRow("04", "00000000", 0)]
        [DataRow("24", "20000000A50000000000000000000000000000000000000000000000000000000000005A", 32)]
        public void MountInputKeepsAbsentEmptyAndPresentFingerprintsDistinct(string memberSize, string definition, int? definitionLength)
        {
            const string digest = "20000000A50000000000000000000000000000000000000000000000000000000000005A";
            byte[] original = Convert.FromHexString($"08080804042424{memberSize}04000000000000594000000000000000000300000001000000{digest}{digest}{definition}FFFFFFFF");
            EndOfTrainMountInput input = Assert.IsInstanceOfType<EndOfTrainMountInput>(JournalPayloadCodec.DecodeInput(JournalInputKind.EndOfTrainMount, original));
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);

            Assert.AreEqual(definitionLength, input.StockDefinitionHash.IsDefault ? null : input.StockDefinitionHash.Length);
            Assert.AreEqual((byte)20, (byte)kind);
            Assert.AreSequenceEqual(original, payload);
        }
    }
}
