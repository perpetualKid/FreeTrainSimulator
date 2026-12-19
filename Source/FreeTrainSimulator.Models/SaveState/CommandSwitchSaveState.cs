using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CommandSwitchSaveState
    {
        public bool CommandSwitch { get; init; }
        public bool CommandButtonOn { get; init; }
        public bool CommandButtonOff { get; init; }
        public bool State { get; init; }
    }
}
