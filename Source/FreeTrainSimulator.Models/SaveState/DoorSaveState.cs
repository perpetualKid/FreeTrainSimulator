using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DoorSaveState
    {
        public DoorState DoorState { get; init; }
        public bool Locked { get; init; }
    }
}
