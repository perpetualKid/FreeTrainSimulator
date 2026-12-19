using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TriggerActivationSaveState
    {
        public int ActivatedTrain { get; init; }
        public TriggerActivationType ActivationType { get; init; }
        public int PlatformId { get; init; }
        public string ActivatedTrainName { get; init; }
    }
}
