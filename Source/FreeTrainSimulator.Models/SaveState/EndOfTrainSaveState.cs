using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record EndOfTrainSaveState
    {
        public int DeviceId { get; init; }
        public EndOfTrainState EndOfTrainState { get; init; }
    }
}
