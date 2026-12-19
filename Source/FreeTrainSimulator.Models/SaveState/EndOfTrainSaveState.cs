using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class EndOfTrainSaveState : SaveStateBase
    {
        public int DeviceId { get; set; }
        public EndOfTrainState EndOfTrainState { get; set; }
    }
}
