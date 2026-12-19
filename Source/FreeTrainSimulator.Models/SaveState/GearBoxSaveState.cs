using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record GearBoxSaveState
    {
        public int GearIndex { get; init; }
        public int NextGearIndex { get; init; }
        public bool GearedUp { get; init; }
        public bool GearedDown { get; init; }
        public bool ClutchActive { get; init; }
        public float ClutchValue { get; init; }
        public bool ManualGearUp { get; init; }
        public bool ManualGearDown { get; init; }
        public bool ManualGearChange { get; init; }
        public double ManualGearTimer { get; init; }
    }
}
