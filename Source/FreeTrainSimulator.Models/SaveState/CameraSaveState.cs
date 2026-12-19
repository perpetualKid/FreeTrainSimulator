using System.Numerics;

using FreeTrainSimulator.Common.Position;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>Captured viewer camera state shared by game saves and clean Continue snapshots.</summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record CameraSaveState
    {
        public WorldLocation Location { get; init; }
        public float FieldOfView { get; init; }
        public WorldLocation TargetLocation { get; init; }
        public int AttachedTrainCarIndex { get; init; }
        public float Distance { get; init; }
        public bool BrowseTracking { get; init; }
        public bool BrowseForward { get; init; }
        public bool BrowseBackward { get; init; }
        public Vector3 TrackingPosition { get; init; }
        public Vector3 TrackingRotation { get; init; }
        public Vector3 TrackingRotationStart { get; init; }
        public int SideLocation { get; init; }
        public bool UsingRearCab { get; init; }
        public int CurrentViewPoint { get; init; }
        public int PreviousViewPoint { get; init; }
        public string CarId { get; init; }
        public Vector3 MovementAccumulator { get; init; }
        public WorldLocation? TracksideAnchor { get; init; }
        public float TracksideAltitudeOffset { get; init; }
    }
}
