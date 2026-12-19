using FreeTrainSimulator.Models.Settings;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Subsystem state decoded only when opening a pinned save.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record GameSavePayload
    {
        public SimulatorSaveState Simulator { get; init; }
        public ViewerSaveState Viewer { get; init; }
        public ActivityEvaluationState Evaluation { get; init; }
        public ProfileSelectionsModel ProfileSelections { get; init; }
    }
}