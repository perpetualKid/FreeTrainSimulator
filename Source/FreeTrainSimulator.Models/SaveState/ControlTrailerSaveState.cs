using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ControlTrailerSaveState
    {
        public ControllerSaveState GearboxControllerSaveState { get; init; }
        public int GearBoxIndication { get; init; }
        public int GearIndex { get; init; }
    }
}
