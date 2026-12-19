using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial class AuthoritySaveState : SaveStateBase
    {
        public EndAuthorityType EndAuthorityType { get; set; }
        public int LastReservedSection { get; set; }
        public float Distance { get; set; }
    }
}
