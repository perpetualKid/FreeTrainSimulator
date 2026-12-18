using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class CommandSwitchSaveState : SaveStateBase
    {
        public bool CommandSwitch { get; set; }
        public bool CommandButtonOn { get; set; }
        public bool CommandButtonOff { get; set; }
        public bool State { get; set; }
    }
}
