using System;
using System.IO;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Tests.Orts.Commanding
{
    [TestClass]
    public class JournalFingerprintCodecTests
    {
        [TestMethod]
        [DataRow(DistributedPowerAction.MoveToBack, 42.5, 0, true, true)]
        [DataRow(DistributedPowerAction.DynamicBrake, 42.5, 0, true, false)]
        [DataRow(DistributedPowerAction.Increase, double.NaN, 0, true, false)]
        [DataRow(DistributedPowerAction.Decrease, 42.5, null, true, false)]
        [DataRow(DistributedPowerAction.Idle, 42.5, 0, false, false)]
        [DataRow((DistributedPowerAction)99, 42.5, 0, true, false)]
        public void DistributedPowerJournalTagValidatesReusableRequest(DistributedPowerAction action, double clock, int? leadIndex, bool fingerprintValid, bool accepted)
        {
            DistributedPowerInput input = new DistributedPowerInput
            {
                ClockTime = clock,
                Request = new DistributedPowerRequest
                {
                    Action = action,
                    TrainNumber = 1,
                    LeadIndex = leadIndex,
                    ConsistFingerprint = new string(fingerprintValid ? 'A' : 'a', 64),
                },
            };
            if (accepted)
            {
                (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);
                Assert.AreEqual((byte)40, (byte)kind);
                Assert.AreEqual(input, JournalPayloadCodec.DecodeInput(kind, payload));
            }
            else
            {
                byte[] payload = MemoryPackSerializer.Serialize(input);
                Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(JournalInputKind.DistributedPower, payload));
            }
        }

        [TestMethod]
        public void SteamFiringRatePreservesJournalInputLayout()
        {
            SteamHandleRequest request = new SteamHandleRequest { Control = SteamHandleControl.FiringRate, Action = SteamHandleAction.Increase, Value = null };
            // The original firing-rate class used the same MemoryPack layout as the blower class.
            byte[] original = MemoryPackSerializer.Serialize(new JournalSteamBlowerInput(42.5) { Request = request });
            JournalSteamFiringRateInput input = Assert.IsInstanceOfType<JournalSteamFiringRateInput>(JournalPayloadCodec.DecodeInput((JournalInputKind)39, original));
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);

            Assert.AreEqual(42.5, input.ClockTime);
            Assert.AreEqual(request, input.Request);
            Assert.AreEqual((byte)39, (byte)kind);
            Assert.AreSequenceEqual(original, payload);
        }

        [TestMethod]
        [DataRow(SteamHandleControl.Blower, SteamHandleAction.Increase, null)]
        [DataRow(SteamHandleControl.FiringRate, SteamHandleAction.SetValue, 0.5f)]
        [DataRow(SteamHandleControl.FiringRate, SteamHandleAction.Stop, 0.5f)]
        public void SteamFiringRateRejectsInvalidRequests(SteamHandleControl control, SteamHandleAction action, float? value)
        {
            JournalSteamFiringRateInput input = new JournalSteamFiringRateInput(0)
            {
                Request = new SteamHandleRequest { Control = control, Action = action, Value = value },
            };
            byte[] payload = MemoryPackSerializer.Serialize(input);

            Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(JournalInputKind.SteamFiringRate, payload));
        }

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
