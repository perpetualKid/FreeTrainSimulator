using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>The saved reversal locations and actions for a route leg.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitReversalInfoSaveState
    {
        public bool Valid { get; init; }
        public int LastDivergeIndex { get; init; }
        public int FirstDivergeIndex { get; init; }
        public int DivergeSectorIndex { get; init; }
        public float DivergeOffset { get; init; }
        public bool SignalAvailable { get; init; }
        public bool SignalUsed { get; init; }
        public int LastSignalIndex { get; init; }
        public int FirstSignalIndex { get; init; }
        public int SignalSectorIndex { get; init; }
        public float SignalOffset { get; init; }
        public float ReverseReversalOffset { get; init; }
        public int ReversalIndex { get; init; }
        public int ReversalSectionIndex { get; init; }
        public bool ReversalActionInserted { get; init; }
    }
}
