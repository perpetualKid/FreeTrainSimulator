using System.Collections.ObjectModel;

using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class CabRendererSaveState : SaveStateBase
    {
        public Collection<string> ActiveScreens { get; private set; } = new Collection<string>();
    }
}
