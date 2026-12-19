using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record AiTrainSaveState
    {
        public int PlayerLocomotiveIndex { get; init; }
        public int? StartTime { get; init; }
        public float MaxAcceleration { get; init; }
        public float MaxDeceleration { get; init; }
        public bool PowerState { get; init; }
        public int Alpha10 { get; init; }
        public AiMovementState MovementState { get; init; }
        public float Efficiency { get; init; }
        public float MaxVelocity { get; init; }
        public bool UnconditionalAttach { get; init; }
        public float DoorsCloseAdvance { get; init; }
        public float DoorsOpenDelay { get; init; }
        public LevelCrossingHornPattern LevelCrossingHornPattern { get; init; }
        public ImmutableArray<TrafficItemSaveState> TrafficItemSaveStates { get; init; }
    }
}
