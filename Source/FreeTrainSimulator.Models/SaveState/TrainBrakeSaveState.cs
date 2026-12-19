using FreeTrainSimulator.Common;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrainBrakeSaveState
    {
        public double EqualReservoirPressure { get; init; }
        public double BrakeLine2Pressure { get; init; }
        public double BrakeLine3Pressure { get; init; }
        public double BrakeLine4Pressure { get; init; }
        public RetainerSetting RetainerSetting { get; init; }
        public int RetainerPercent { get; init; }
        public double TrainBrakePipeVolume { get; init; }
        public double TrainBrakeCylinderVolume { get; init; }
        public double TrainBrakeSystemVolume { get; init; }
        public double CurrentTrainBrakeSystemVolume { get; init; }
        public bool VacuumBrakeEqualizerLocomotive { get; init; }
    }
}
