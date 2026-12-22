using FreeTrainSimulator.Models.Settings;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>A full pinned save extending the header with captured subsystem state.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record GameSaveState : GameSaveHeader
    {
        private readonly ProfileSelectionsModel profileSelections;

        public SimulatorSaveState Simulator { get; init; }
        public ViewerSaveState Viewer { get; init; }
        public ActivityEvaluationState Evaluation { get; init; }

        /// <summary>Launch selections detached from the mutable runtime and settings callers.</summary>
        public ProfileSelectionsModel ProfileSelections
        {
            get => profileSelections == null ? null : profileSelections with { };
            init => profileSelections = value == null ? null : value with { };
        }
    }
}
