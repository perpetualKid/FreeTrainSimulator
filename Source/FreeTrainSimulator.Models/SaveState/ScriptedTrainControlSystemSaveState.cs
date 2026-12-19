using System.Collections.Immutable;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ScriptedTrainControlSystemSaveState
    {
        public string ScriptName { get; init; }

        /// <summary>Script bytes; the original sequence encoded missing data as an empty payload.</summary>
        public ImmutableArray<byte> ScriptState
        {
            get;
            init => field = value.IsDefault ? [] : value;
        } = [];

        /// <summary>Last requested switch states, independent of the script's own snapshot.</summary>
        public ImmutableDictionary<int, bool> IndexedSwitches { get; init; }

        /// <summary>Latched button callback states; transient momentary presses are omitted.</summary>
        public ImmutableDictionary<int, bool> IndexedLatchedButtons { get; init; }

        /// <summary>Built-in vigilance state; absent for older saves and custom scripts.</summary>
        public BuiltInVigilanceSaveState BuiltInVigilance { get; init; }
    }
}
