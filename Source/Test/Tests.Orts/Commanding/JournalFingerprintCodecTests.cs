using System;
using System.Collections.Immutable;
using System.IO;

using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

namespace Tests.Orts.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class JournalFingerprintCodecTests
    {
        [TestMethod]
        [DataRow(SpeedRegulatorMode.Manual, 1.0125f, true)]
        [DataRow(SpeedRegulatorMode.Manual, float.NaN, false)]
        [DataRow(SpeedRegulatorMode.Manual, float.PositiveInfinity, false)]
        [DataRow(SpeedRegulatorMode.Auto, 0f, false)]
        [DataRow(SpeedRegulatorMode.Auto, null, true)]
        public void CabMultiPositionTagValidatesManualThrottle(SpeedRegulatorMode mode, float? throttle, bool accepted)
        {
            CabMultiPositionInput input = new CabMultiPositionInput
            {
                ClockTime = 42.5,
                ControllerId = 0,
                Step = 0,
                Dragging = false,
                DetentBefore = CruiseControllerPosition.ThrottleIncrease,
                ArmedBefore = true,
                RegulatorBefore = mode,
                SelectorBefore = SpeedSelectorMode.On,
                ImmediateIncreaseReturn = false,
                ImmediateDecreaseReturn = false,
                SelectsOnAtIncrease = mode == SpeedRegulatorMode.Auto,
                ManualThrottleBefore = throttle,
            };
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);
            Assert.AreEqual((byte)55, (byte)kind);
            if (accepted)
                Assert.AreEqual(input, JournalPayloadCodec.DecodeInput(kind, payload));
            else
                Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(kind, payload));
        }

        [TestMethod]
        [DataRow(SteamHandleControl.Cutoff, SteamHandleAction.SetPercent, -75f, true)]
        [DataRow(SteamHandleControl.Damper, SteamHandleAction.Decrease, null, true)]
        [DataRow(SteamHandleControl.FireboxDoor, SteamHandleAction.Stop, null, true)]
        [DataRow(SteamHandleControl.SmallEjector, SteamHandleAction.Increase, null, false)]
        [DataRow(SteamHandleControl.Damper, SteamHandleAction.SetPercent, 50f, false)]
        [DataRow(SteamHandleControl.FireboxDoor, SteamHandleAction.SetValue, float.NaN, false)]
        public void SteamCabHandleTagValidatesControlAndAction(SteamHandleControl control, SteamHandleAction action, float? value, bool accepted)
        {
            JournalSteamCabHandleInput input = new JournalSteamCabHandleInput
            {
                ClockTime = 42.5,
                Request = new SteamHandleRequest { Control = control, Action = action, Value = value },
            };
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);
            Assert.AreEqual((byte)43, (byte)kind);
            if (accepted)
                Assert.AreEqual(input, JournalPayloadCodec.DecodeInput(kind, payload));
            else
                Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(kind, payload));
        }

        [TestMethod]
        [DataRow(0.25f, true)]
        [DataRow(0f, true)]
        [DataRow(-1f, false)]
        [DataRow(float.NaN, false)]
        public void NotchedDynamicBrakeKeyTagValidatesEngagementDelay(float delay, bool accepted)
        {
            NotchedDynamicBrakeKeyInput input = new NotchedDynamicBrakeKeyInput
            {
                ClockTime = 42.5, Increase = false, Pressed = true, EngagementDelay = delay,
            };
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);
            Assert.AreEqual((byte)42, (byte)kind);
            if (accepted)
                Assert.AreEqual(input, JournalPayloadCodec.DecodeInput(kind, payload));
            else
                Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(kind, payload));
        }

        [TestMethod]
        [DataRow(OutOfControlReason.PassedAtDanger, TrainControlMode.Explorer, 42.5, 32, true)]
        [DataRow(OutOfControlReason.RearPassedAtDanger, TrainControlMode.Explorer, 42.5, 32, false)]
        [DataRow(OutOfControlReason.PassedAtDanger, TrainControlMode.Manual, 42.5, 32, false)]
        [DataRow(OutOfControlReason.PassedAtDanger, TrainControlMode.Explorer, double.NaN, 32, false)]
        [DataRow(OutOfControlReason.PassedAtDanger, TrainControlMode.Explorer, 42.5, 0, false)]
        public void OutOfControlResetJournalTagValidatesReusableRequest(OutOfControlReason reason, TrainControlMode mode, double clock, int digestSize, bool accepted)
        {
            OutOfControlResetInput input = new OutOfControlResetInput
            {
                ClockTime = clock,
                Request = new OutOfControlResetRequest
                {
                    TrainNumber = 1,
                    LeadIndex = 0,
                    LeadCarId = "1 - 0",
                    LeadStockPath = "test\\lead.eng",
                    Reason = reason,
                    ModeBeforeIncident = mode,
                    IncidentAssetIndex = 0,
                },
                BoundaryDigest = new byte[digestSize].ToImmutableArray(),
            };
            if (accepted)
            {
                (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);
                Assert.AreEqual((byte)41, (byte)kind);
                OutOfControlResetInput decoded = Assert.IsInstanceOfType<OutOfControlResetInput>(JournalPayloadCodec.DecodeInput(kind, payload));
                Assert.AreEqual(input.ClockTime, decoded.ClockTime);
                Assert.AreEqual(input.Request, decoded.Request);
                Assert.AreSequenceEqual(input.BoundaryDigest, decoded.BoundaryDigest);
            }
            else
            {
                byte[] payload = MemoryPackSerializer.Serialize(input);
                Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(JournalInputKind.OutOfControlReset, payload));
            }
        }

        [TestMethod]
        [DataRow(DistributedPowerAction.MoveToBack, 42.5, 0, true, true)]
        [DataRow(DistributedPowerAction.DynamicBrake, 42.5, 0, true, true)]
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
            JournalSteamBlowerInput restored = MemoryPackSerializer.Deserialize<JournalSteamBlowerInput>(payload);
            Assert.AreEqual(input.ClockTime, restored.ClockTime);
            Assert.AreEqual(request, restored.Request);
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
        [DataRow(SteamValve.Blowdown, null, false)]
        [DataRow((SteamValve)99, false, false)]
        [DataRow(SteamValve.Blowdown, false, true)]
        public void SteamValveJournalDistinguishesMissingStateFromClosed(SteamValve valve, bool? open, bool accepted)
        {
            SteamValveRequest request = new SteamValveRequest { Valve = valve, Open = open };
            JournalSteamValveInput input = new JournalSteamValveInput(42.5) { Request = request };
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);

            if (accepted)
            {
                JournalSteamValveInput decoded = Assert.IsInstanceOfType<JournalSteamValveInput>(JournalPayloadCodec.DecodeInput(kind, payload));
                Assert.AreEqual(request, decoded.Request);
            }
            else
            {
                InvalidDataException error = Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(kind, payload));
                Assert.AreEqual("Invalid journal steam valve request.", error.Message);
            }
        }

        [TestMethod]
        [DataRow(null)]
        [DataRow((SteamGearPosition)99)]
        public void SteamGearRejectsInvalidDecodedPosition(SteamGearPosition? position)
        {
            JournalSteamGearInput input = new JournalSteamGearInput(42.5) { Position = position };
            (JournalInputKind kind, byte[] payload) = JournalPayloadCodec.EncodeInput(input);

            JournalSteamGearInput decoded = JournalPayloadCodec.Decode<JournalSteamGearInput>(payload);
            Assert.AreEqual(position, decoded.Position);
            Assert.IsFalse(((IJournalInput)decoded).PayloadValid());
            InvalidDataException error = Assert.ThrowsExactly<InvalidDataException>(() => JournalPayloadCodec.DecodeInput(kind, payload));
            Assert.AreEqual("Invalid journal steam gear position.", error.Message);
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
            EndOfTrainMountInput restored = Assert.IsInstanceOfType<EndOfTrainMountInput>(JournalPayloadCodec.DecodeInput(kind, payload));
            SnapshotAssert.AreEquivalent(input, restored);
            Assert.IsNull(restored.MountedDeviceId);
            Assert.AreSequenceEqual(Convert.FromHexString(digest)[sizeof(int)..], restored.ConsistHash);
            Assert.AreSequenceEqual(restored.ConsistHash, restored.StockPathHash);
            if (definitionLength == 32)
                Assert.AreSequenceEqual(restored.ConsistHash, restored.StockDefinitionHash);
        }
    }
}
