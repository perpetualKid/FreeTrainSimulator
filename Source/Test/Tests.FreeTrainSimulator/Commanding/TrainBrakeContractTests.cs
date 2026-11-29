using System;

using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class TrainBrakeContractTests
    {
        [TestMethod]
        [DataRow(true, 0.8f)]
        [DataRow(false, 0.2f)]
        [DataRow(true, null)]
        public void AdjustmentRoundTripPreservesNullableTargetAndAppendLayout(bool increase, float? target)
        {
            TrainBrakeAdjustment adjustment = new TrainBrakeAdjustment(increase, target);
            byte[] bytes = MemoryPackSerializer.Serialize(adjustment);
            TrainBrakeAdjustment copy = MemoryPackSerializer.Deserialize<TrainBrakeAdjustment>(bytes);
            TrainBrakeAdjustmentV2 appended = MemoryPackSerializer.Deserialize<TrainBrakeAdjustmentV2>(bytes);

            Assert.AreEqual(increase, copy.Increase);
            Assert.AreEqual(target, copy.Target);
            Assert.AreEqual(increase, appended.Increase);
            Assert.AreEqual(target, appended.Target);
            Assert.AreEqual(0, appended.Marker);

            TrainBrakeAdjustment newer = MemoryPackSerializer.Deserialize<TrainBrakeAdjustment>(MemoryPackSerializer.Serialize(new TrainBrakeAdjustmentV2(increase, target, 29)));
            Assert.AreEqual(increase, newer.Increase);
            Assert.AreEqual(target, newer.Target);
        }

        [TestMethod]
        [DataRow(0.05f)]
        [DataRow(0.35f)]
        [DataRow(-0.2f)]
        [DataRow(1.2f)]
        public void ValueRoundTripKeepsRawInputRatherThanClampingOrConvertingToARamp(float value)
        {
            byte[] bytes = MemoryPackSerializer.Serialize(new TrainBrakeValue(value));
            TrainBrakeValue copy = MemoryPackSerializer.Deserialize<TrainBrakeValue>(bytes);
            TrainBrakeValueV2 appended = MemoryPackSerializer.Deserialize<TrainBrakeValueV2>(bytes);
            Assert.AreEqual(value, copy.Value);
            Assert.AreEqual(value, appended.Value);
            Assert.AreEqual(0, appended.Marker);
            TrainBrakeValue newer = MemoryPackSerializer.Deserialize<TrainBrakeValue>(
                MemoryPackSerializer.Serialize(new TrainBrakeValueV2(value, 29)));
            Assert.AreEqual(value, newer.Value);
        }

        [TestMethod]
        [DataRow(float.NaN)]
        [DataRow(float.PositiveInfinity)]
        [DataRow(float.NegativeInfinity)]
        public void ContractsRejectNonFiniteControllerInputs(float value)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TrainBrakeValue(value));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TrainBrakeAdjustment(true, value));
        }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class TrainBrakeAdjustmentV2
    {
        /// <summary>Gets the unchanged direction member.</summary>
        public bool Increase { get; init; }
        /// <summary>Gets the unchanged nullable target member.</summary>
        public float? Target { get; init; }
        /// <summary>Gets the appended fixture member.</summary>
        public int Marker { get; init; }

        public TrainBrakeAdjustmentV2(bool increase, float? target, int marker)
        {
            Increase = increase;
            Target = target;
            Marker = marker;
        }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class TrainBrakeValueV2
    {
        /// <summary>Gets the unchanged raw input member.</summary>
        public float Value { get; init; }
        /// <summary>Gets the appended fixture member.</summary>
        public int Marker { get; init; }

        public TrainBrakeValueV2(float value, int marker)
        {
            Value = value;
            Marker = marker;
        }
    }
}