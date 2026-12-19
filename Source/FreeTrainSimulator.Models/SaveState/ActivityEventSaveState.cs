using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ActivityEventSaveState
    {
        public int TimesTriggered { get; init; }
        public bool Enabled { get; init; }
        public int ActivationLevel { get; init; }
    }
}
