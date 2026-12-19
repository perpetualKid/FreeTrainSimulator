using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DieselLocomotiveSaveState
    {
        public ControllerSaveState GearboxControllerSaveState { get; init; }
        public float DieselLevel { get; init; }
        public ImmutableArray<DieselEngineSaveState> EngineSaveStates { get; init; }
    }
}
