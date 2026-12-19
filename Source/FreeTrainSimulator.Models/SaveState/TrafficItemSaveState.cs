using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class TrafficItemSaveState : SaveStateBase
    {
        public float Efficiency { get; set; }
        public int PlatformStartId { get; set; }
    }
}
