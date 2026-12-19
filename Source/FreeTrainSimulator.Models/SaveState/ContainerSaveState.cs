using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Models.SaveState
{
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record ContainerSaveState
    {
        public string Name { get; init; }
        public string ShapeFileFolder { get; init; }
        public string ShapeFileName { get; init; }
        public string LoadFilePath { get; init; }
        public Vector3 ShapeOffset { get; init; }
        public ContainerType ContainerType { get; init; }
        public bool Flipped { get; init; }
        public float Mass { get; init; }
        public float EmptyMass { get; init; }
        public float MaxMass { get; init; }
        public Matrix RelativeStationPosition { get; init; }
    }
}
