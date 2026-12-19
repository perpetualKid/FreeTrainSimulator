using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CouplerSaveState
    {
        public bool Rigid { get; init; }
        public float R0X { get; init; }
        public float R0Y { get; init; }
        public float R0Delta { get; init; }
        public float Stiffness1 { get; init; }
        public float Stiffness2 { get; init; }
        public float CouplerSlackA { get; init; }
        public float CouplerSlackB { get; init; }
        public float Break1 { get; init; }
        public float Break2 { get; init; }
    }
}
