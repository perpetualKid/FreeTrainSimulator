using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;


using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Switch, occupation, and deadlock state for one track circuit.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackCircuitSectionSaveState
    {
        // Keep the original dictionary and nested value formatters, including enumeration order.
        public int Index { get; init; }
        [MemoryPackIgnore]
        public TrackCircuitPinMatrix ActivePins { get; init; }

        // Preserve the rectangular array formatter and both dimensions on the wire.
#pragma warning disable CA1814
        [MemoryPackInclude]
        private TrackCircuitPinSaveState[,] SerializedActivePins
        {
            get => ActivePins?.ToArray();
            init => ActivePins = value == null ? null : new TrackCircuitPinMatrix(value);
        }
#pragma warning restore CA1814

        public int JunctionSetManual { get; init; }
        public int JunctionLastRoute { get; init; }
        public TrackCircuitStateSaveState TrackCircuitState { get; init; }
        [MemoryPackIgnore]
        public SaveStateMap<int, ImmutableArray<int>> DeadlockTraps { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, List<int>> SerializedDeadlockTraps
        {
            get => DeadlockTraps?.ToDictionary(list => list.IsDefault ? null : list.ToList());
            init => DeadlockTraps = SaveStateMap<int, ImmutableArray<int>>.Capture(value, list => list == null ? default : list.ToImmutableArray());
        }

        public ImmutableArray<int> DeadlocksActive { get; init; }
        public ImmutableArray<int> DeadlocksAwaited { get; init; }
        public int DeadlockReference { get; init; }
        [MemoryPackIgnore]
        public SaveStateMap<int, int> DeadlockBoundaries { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> SerializedDeadlockBoundaries
        {
            get => DeadlockBoundaries?.ToDictionary();
            init => DeadlockBoundaries = SaveStateMap<int, int>.Capture(value);
        }

    }
}
