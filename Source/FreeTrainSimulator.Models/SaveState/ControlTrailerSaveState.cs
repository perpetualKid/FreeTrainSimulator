using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ControlTrailerSaveState : SaveStateBase
    {
        public ControllerSaveState GearboxControllerSaveState { get; set; }
        public int GearBoxIndication { get; set; }
        public int GearIndex { get; set; }
    }
}
