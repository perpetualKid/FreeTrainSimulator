using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record PantographSaveState
    {
        public PantographState PantographState { get; init; }
        public double Time { get; init; }
        public double Delay { get; init; }
    }
}
