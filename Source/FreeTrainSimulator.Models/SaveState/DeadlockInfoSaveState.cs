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
        public SaveStateMap<int, ImmutableArray<int>> PathReferences { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, List<int>> SerializedPathReferences
        {
            get => PathReferences?.ToDictionary(list => list.IsDefault ? null : list.ToList());
            init => PathReferences = SaveStateMap<int, ImmutableArray<int>>.Capture(value, list => list == null ? default : list.ToImmutableArray());
        }

        [MemoryPackIgnore]
        public SaveStateMap<int, ImmutableArray<int>> TrainReferences { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, List<int>> SerializedTrainReferences
        {
            get => TrainReferences?.ToDictionary(list => list.IsDefault ? null : list.ToList());
            init => TrainReferences = SaveStateMap<int, ImmutableArray<int>>.Capture(value, list => list == null ? default : list.ToImmutableArray());
        }

        [MemoryPackIgnore]
        public SaveStateMap<int, SaveStateMap<int, bool>> TrainLengthFit { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Dictionary<int, bool>> SerializedTrainLengthFit
        {
            get => TrainLengthFit?.ToDictionary(map => map?.ToDictionary());
            init => TrainLengthFit = SaveStateMap<int, SaveStateMap<int, bool>>.Capture(value, SaveStateMap<int, bool>.Capture);
        }

        [MemoryPackIgnore]
        public SaveStateMap<int, int> TrainOwnPath { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> SerializedTrainOwnPath
        {
            get => TrainOwnPath?.ToDictionary();
            init => TrainOwnPath = SaveStateMap<int, int>.Capture(value);
        }

        [MemoryPackIgnore]
        public SaveStateMap<int, int> InverseInfo { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, int> SerializedInverseInfo
        {
            get => InverseInfo?.ToDictionary();
            init => InverseInfo = SaveStateMap<int, int>.Capture(value);
        }

        [MemoryPackIgnore]
        public SaveStateMap<int, SaveStateMap<int, int>> TrainSubpathIndex { get; init; }

        [MemoryPackInclude]
        private Dictionary<int, Dictionary<int, int>> SerializedTrainSubpathIndex
        {
            get => TrainSubpathIndex?.ToDictionary(map => map?.ToDictionary());
            init => TrainSubpathIndex = SaveStateMap<int, SaveStateMap<int, int>>.Capture(value, SaveStateMap<int, int>.Capture);
        }

        public int NextTrainSubpathIndex { get; init; }
    }
}
