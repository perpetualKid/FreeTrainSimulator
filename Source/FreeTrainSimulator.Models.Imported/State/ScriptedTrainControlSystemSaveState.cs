using System.Buffers;
using System.Collections.Immutable;

using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.Imported.State
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class ScriptedTrainControlSystemSaveState : SaveStateBase
    {
        public string ScriptName { get; set; }
        public ReadOnlySequence<byte> ScriptState { get; set; }

        /// <summary>Last requested switch states, independent of the script's own snapshot.</summary>
        public ImmutableDictionary<int, bool> IndexedSwitches { get; set; }

        /// <summary>Latched button callback states; transient momentary presses are omitted.</summary>
        public ImmutableDictionary<int, bool> IndexedLatchedButtons { get; set; }

        /// <summary>Built-in vigilance state; absent for older saves and custom scripts.</summary>
        public BuiltInVigilanceSaveState BuiltInVigilance { get; set; }
    }
}
