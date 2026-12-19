using System.Collections.Generic;
using System.Collections.Immutable;


using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Saved signalling state in route signal and circuit order.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record SignalEnvironmentSaveState
    {
        // Keep the original dictionary and nested value formatters, including enumeration order.
        public ImmutableArray<SignalSaveState> Signals { get; init; }
        public int TrackCircuitSectionsCount { get; init; }
        public ImmutableArray<TrackCircuitSectionSaveState> TrackCircuitSections { get; init; }
        public bool LocationPassingPathsEnabled { get; init; }
        [MemoryPackIgnore]
        public SaveStateMap<int, int> DeadlockReferences { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> SerializedDeadlockReferences
        {
            get => DeadlockReferences?.ToDictionary();
            init => DeadlockReferences = SaveStateMap<int, int>.Capture(value);
        }

        public int GlobalDeadlockIndex { get; init; }
        [MemoryPackIgnore]
        public SaveStateMap<int, DeadlockInfoSaveState> DeadlockDetails { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, DeadlockInfoSaveState> SerializedDeadlockDetails
        {
            get => DeadlockDetails?.ToDictionary();
            init => DeadlockDetails = SaveStateMap<int, DeadlockInfoSaveState>.Capture(value);
        }

    }
}
