using System;
using System.Collections.ObjectModel;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class TrainBrakeCaptureContractTests
    {
        [TestMethod]
        public void HeaderAppendToleranceIsIndependentOfTheMotionPayload()
        {
            Guid identity = Guid.NewGuid();
            ContinuousInteractionHeader header = new ContinuousInteractionHeader(identity, 100, 99,
                ContinuousInteractionPhase.Progress, true, ContinuousInteractionEndReason.None);
            ContinuousInteractionHeaderV2 appended = MemoryPackSerializer.Deserialize<ContinuousInteractionHeaderV2>(MemoryPackSerializer.Serialize(header));
            Assert.AreEqual(identity, appended.InteractionId);
            Assert.AreEqual(100, appended.StartClock);
            Assert.AreEqual(99, appended.CaptureClock, "Clock controls may move observations backwards.");
            Assert.AreEqual(ContinuousInteractionPhase.Progress, appended.Phase);
            Assert.IsTrue(appended.ReplayOrigin);
            Assert.AreEqual(ContinuousInteractionEndReason.None, appended.EndReason);
            Assert.AreEqual(0, appended.Marker);
            ContinuousInteractionHeader restored = MemoryPackSerializer.Deserialize<ContinuousInteractionHeader>(MemoryPackSerializer.Serialize(
                new ContinuousInteractionHeaderV2(identity, 100, 102, ContinuousInteractionPhase.Completed, true, ContinuousInteractionEndReason.Replaced, 29)));
            Assert.AreEqual(identity, restored.InteractionId);
            Assert.AreEqual(100, restored.StartClock);
            Assert.AreEqual(102, restored.CaptureClock);
            Assert.AreEqual(ContinuousInteractionPhase.Completed, restored.Phase);
            Assert.IsTrue(restored.ReplayOrigin);
            Assert.AreEqual(ContinuousInteractionEndReason.Replaced, restored.EndReason);
        }

        [TestMethod]
        public void OlderOuterControllerLayoutDecodesWithNoCaptureExtension()
        {
            ControllerSaveStateV1 older = new ControllerSaveStateV1
            {
                ControllerType = ControllerType.BrakeController,
                CurrentValue = 0.35f,
                MinimumValue = 0,
                MaximumValue = 1,
                StepSize = 0.1f,
                NotchIndex = 1,
                NotchStates = new Collection<NotchSaveState> { new NotchSaveState { CurrentValue = 0.1f, Smooth = true } },
                EmergencyBrake = true,
                TcsEmergencyBrake = true,
                TcsFullServiceBrake = true,
            };
            ControllerSaveState copy = MemoryPackSerializer.Deserialize<ControllerSaveState>(MemoryPackSerializer.Serialize(older));
            Assert.AreEqual(older.ControllerType, copy.ControllerType);
            Assert.AreEqual(older.CurrentValue, copy.CurrentValue);
            Assert.AreEqual(older.MaximumValue, copy.MaximumValue);
            Assert.AreEqual(older.StepSize, copy.StepSize);
            Assert.AreEqual(older.NotchIndex, copy.NotchIndex);
            Assert.HasCount(1, copy.NotchStates);
            Assert.IsTrue(copy.NotchStates[0].Smooth);
            Assert.IsTrue(copy.EmergencyBrake);
            Assert.IsTrue(copy.TcsEmergencyBrake);
            Assert.IsTrue(copy.TcsFullServiceBrake);
            Assert.IsNull(copy.TrainBrakeCapture);
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void CaptureRejectsProgressWithChangedOriginalMetadata(bool changedOrigin)
        {
            Guid identity = Guid.NewGuid();
            TrainBrakeMotionState motion = new TrainBrakeMotionState(0.1f, 0.15f, 1, 1, 2, false);
            TrainBrakeInteractionObservation start = new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(identity, 100, 100,
                ContinuousInteractionPhase.Started, false, ContinuousInteractionEndReason.None), motion);
            TrainBrakeInteractionObservation progress = new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(identity, changedOrigin ? 100 : 101, 102,
                ContinuousInteractionPhase.Progress, changedOrigin, ContinuousInteractionEndReason.None), motion);
            Assert.ThrowsExactly<ArgumentException>(() => new TrainBrakeCaptureState(start, progress, null));
        }

        [TestMethod]
        public void SerializedInactiveCaptureCannotContainUnownedMotion()
        {
            TrainBrakeMotionState motion = new TrainBrakeMotionState(0.1f, 0.15f, 1, 1, 2, false);
            TrainBrakeInteractionObservation inactive = new TrainBrakeInteractionObservation(new ContinuousInteractionHeader(Guid.Empty, 100, 100,
                ContinuousInteractionPhase.Inactive, false, ContinuousInteractionEndReason.None), motion);
            TrainBrakeCaptureState invalid = new TrainBrakeCaptureState(null,
                new TrainBrakeInteractionObservation(inactive.Header, new TrainBrakeMotionState(0.1f, 0.1f, 1, 0, null, false)), null)
            {
                Current = inactive,
            };
            byte[] bytes = MemoryPackSerializer.Serialize(invalid);
            Assert.ThrowsExactly<ArgumentException>(() => MemoryPackSerializer.Deserialize<TrainBrakeCaptureState>(bytes));
        }

        [TestMethod]
        [DataRow(float.NaN)]
        [DataRow(float.PositiveInfinity)]
        [DataRow(float.NegativeInfinity)]
        public void MotionAndHeaderRejectNonFiniteState(float value)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TrainBrakeMotionState(value, 0, 0, 1, null, false));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TrainBrakeMotionState(0, value, 0, 1, null, false));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new TrainBrakeMotionState(0, 0, 0, 1, value, false));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new ContinuousInteractionHeader(Guid.NewGuid(), value, 0,
                ContinuousInteractionPhase.Started, false, ContinuousInteractionEndReason.None));
        }
    }

    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ContinuousInteractionHeaderV2
    {
        /// <summary>Gets the fixture interaction identity.</summary>
        public Guid InteractionId { get; init; }
        /// <summary>Gets the original interaction clock.</summary>
        public double StartClock { get; init; }
        /// <summary>Gets the observation clock.</summary>
        public double CaptureClock { get; init; }
        /// <summary>Gets the lifecycle phase.</summary>
        public ContinuousInteractionPhase Phase { get; init; }
        /// <summary>Gets the originating ownership.</summary>
        public bool ReplayOrigin { get; init; }
        /// <summary>Gets the terminal reason.</summary>
        public ContinuousInteractionEndReason EndReason { get; init; }
        /// <summary>Gets the appended fixture member.</summary>
        public int Marker { get; init; }

        public ContinuousInteractionHeaderV2(Guid interactionId, double startClock, double captureClock,
            ContinuousInteractionPhase phase, bool replayOrigin, ContinuousInteractionEndReason endReason, int marker)
        {
            InteractionId = interactionId;
            StartClock = startClock;
            CaptureClock = captureClock;
            Phase = phase;
            ReplayOrigin = replayOrigin;
            EndReason = endReason;
            Marker = marker;
        }
    }

    // Independent pre-extension outer layout, intentionally not VersionTolerant.
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    internal sealed partial class ControllerSaveStateV1
    {
        public ControllerType ControllerType { get; set; }
        public float CurrentValue { get; set; }
        public float MinimumValue { get; set; }
        public float MaximumValue { get; set; }
        public float StepSize { get; set; }
        public int NotchIndex { get; set; }
        public Collection<NotchSaveState> NotchStates { get; set; }
        public bool CheckNeutral { get; set; }
        public CruiseControllerPosition ControllerPosition { get; set; }
        public CruiseControllerPosition CurrentPosition { get; set; }
        public double ElapsedTimer { get; set; }
        public bool EmergencyBrake { get; set; }
        public bool Braking { get; set; }
        public bool AnyKeyPressed { get; set; }
        public bool AddPowerMode { get; set; }
        public bool StateChanged { get; set; }
        public bool TcsEmergencyBrake { get; set; }
        public bool TcsFullServiceBrake { get; set; }
    }
}