using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record FreightAnimationSaveState
    {
        public float IntakeOffset { get; init; }
        public float IntakeWidth { get; init; }
        public PickupType PickupType { get; init; }
        public Vector3 Offset { get; init; }
        public float LoadingAreaLength { get; init; }
        public float AboveLoadingAreaLength { get; init; }
        public LoadPosition LoadPosition { get; init; }
        public bool Loaded { get; init; }
        public ContainerSaveState Container { get; init; }
    }
}
