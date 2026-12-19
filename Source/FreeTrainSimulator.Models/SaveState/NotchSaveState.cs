using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record NotchSaveState
    {
        public float CurrentValue { get; init; }
        public bool Smooth { get; init; }
        public ControllerState NotchStateType { get; init; }
    }
}
