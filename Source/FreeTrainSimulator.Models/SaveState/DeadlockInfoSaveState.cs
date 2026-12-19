using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;


using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Passing paths and train indexes for a signalling deadlock.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record DeadlockInfoSaveState
    {
        // Keep the original dictionary and nested value formatters, including enumeration order.
        public int DeadlockIndex { get; init; }
        public ImmutableArray<DeadlockPathInfoSaveState> AvailablePaths { get; init; }
        [MemoryPackIgnore]
        public SaveStateMap<ImmutableArray<int>> PathReferences { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, List<int>> SerializedPathReferences
        {
            get => PathReferences?.ToDictionary(list => list.IsDefault ? null : list.ToList());
            init => PathReferences = SaveStateMap<ImmutableArray<int>>.Capture(value, list => list == null ? default : list.ToImmutableArray());
        }

        [MemoryPackIgnore]
        public SaveStateMap<ImmutableArray<int>> TrainReferences { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, List<int>> SerializedTrainReferences
        {
            get => TrainReferences?.ToDictionary(list => list.IsDefault ? null : list.ToList());
            init => TrainReferences = SaveStateMap<ImmutableArray<int>>.Capture(value, list => list == null ? default : list.ToImmutableArray());
        }

        [MemoryPackIgnore]
        public SaveStateMap<SaveStateMap<bool>> TrainLengthFit { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Dictionary<int, bool>> SerializedTrainLengthFit
        {
            get => TrainLengthFit?.ToDictionary(map => map?.ToDictionary());
            init => TrainLengthFit = SaveStateMap<SaveStateMap<bool>>.Capture(value, SaveStateMap<bool>.Capture);
        }

        [MemoryPackIgnore]
        public SaveStateMap<int> TrainOwnPath { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> SerializedTrainOwnPath
        {
            get => TrainOwnPath?.ToDictionary();
            init => TrainOwnPath = SaveStateMap<int>.Capture(value);
        }

        [MemoryPackIgnore]
        public SaveStateMap<int> InverseInfo { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> SerializedInverseInfo
        {
            get => InverseInfo?.ToDictionary();
            init => InverseInfo = SaveStateMap<int>.Capture(value);
        }

        [MemoryPackIgnore]
        public SaveStateMap<SaveStateMap<int>> TrainSubpathIndex { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Dictionary<int, int>> SerializedTrainSubpathIndex
        {
            get => TrainSubpathIndex?.ToDictionary(map => map?.ToDictionary());
            init => TrainSubpathIndex = SaveStateMap<SaveStateMap<int>>.Capture(value, SaveStateMap<int>.Capture);
        }

        public int NextTrainSubpathIndex { get; init; }
    }
}
