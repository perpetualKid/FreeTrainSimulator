using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>End-of-authority information for one routed train direction.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record AuthoritySaveState
    {
        public EndAuthorityType EndAuthorityType { get; init; }
        public int LastReservedSection { get; init; }
        public float Distance { get; init; }
    }
}
