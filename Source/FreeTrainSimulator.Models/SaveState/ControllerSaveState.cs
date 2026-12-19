using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ControllerSaveState
    {
        public ControllerType ControllerType { get; init; }
        public float CurrentValue { get; init; }
        public float MinimumValue { get; init; }
        public float MaximumValue { get; init; }
        public float StepSize { get; init; }
        public int NotchIndex { get; init; }
        public ImmutableArray<NotchSaveState> NotchStates { get; init; }
        public bool CheckNeutral { get; init; }
        public CruiseControllerPosition ControllerPosition { get; init; }
        public CruiseControllerPosition CurrentPosition { get; init; }
        public double ElapsedTimer { get; init; }
        public bool EmergencyBrake { get; init; }
        public bool Braking { get; init; }
        public bool AnyKeyPressed { get; init; }
        public bool AddPowerMode { get; init; }
        public bool StateChanged { get; init; }
        public bool TcsEmergencyBrake { get; init; }
        public bool TcsFullServiceBrake { get; init; }
        /// <summary>Gets bounded built-in train-brake capture; absent in older snapshots.</summary>
        public TrainBrakeCaptureState TrainBrakeCapture { get; init; }
        public float PreviousNotchValue { get; init; }
        /// <summary>Gets the unsnapped selector position when it must survive a restore.</summary>
        public float? IntermediateValue { get; init; }
    }
}
