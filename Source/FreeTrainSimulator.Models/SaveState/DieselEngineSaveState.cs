using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DieselEngineSaveState
    {
        public DieselEngineState DieselEngineState { get; init; }
        public float Rpm { get; init; }
        public float OutputPower { get; init; }
        public float DieselTemperature { get; init; }
        public bool GovernorEnabled { get; init; }
        public GearBoxSaveState GearboxSaveState { get; init; }

    }
}
