using System.Collections.Immutable;

using FreeTrainSimulator.Common;

using MemoryPack;

using Microsoft.Xna.Framework;

namespace FreeTrainSimulator.Models.SaveState
{
#pragma warning disable CA1815 // Override equals and operator equals on value types
    public readonly struct TrainOnTableItem
#pragma warning restore CA1815 // Override equals and operator equals on value types
    {
        public readonly int TrainNumber;
        public readonly bool FrontOnBoard;
        public readonly bool RearOnBoard;

        public TrainOnTableItem(int train, bool frontOnBoard, bool rearOnBoard)
        {
            TrainNumber = train;
            FrontOnBoard = frontOnBoard;
            RearOnBoard = rearOnBoard;
        }
    }

#pragma warning disable CA1815 // Override equals and operator equals on value types
    public readonly struct ConnectionItem
#pragma warning restore CA1815 // Override equals and operator equals on value types
    {
        public readonly bool Connected;
        public readonly bool SaveStatus;
        public readonly int Target;

        public ConnectionItem(bool connected, bool saveStatus, int target)
        {
            Connected = connected;
            SaveStatus = saveStatus;
            Target = target;
        }
    }


    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record MovingTableSaveState
    {
        public int Index { get; init; }
        public bool ContinousMotion { get; init; }
        public bool MoveToTarget { get; init; }
        public bool MoveToAutoTarget { get; init; }
        public int? TurntableFrameRate { get; init; }
        public int ConnectedTrackEnd { get; init; }
        public bool SendNotifications { get; init; }
        public bool Used { get; init; }
        public Vector3 RelativeFrontTraveller { get; init; }
        public Vector3 RelativeRearTraveller { get; init; }
        public Vector3 FinalFrontTraveller { get; init; }
        public Vector3 FinalRearTraveller { get; init; }
        public ImmutableArray<TrainOnTableItem> TrainsOnTable { get; init; }
        public ImmutableArray<int> WaitingTrains { get; init; }
        public MidpointDirection MotionDirection { get; init; }
        public float Offset { get; init; }
        public ConnectionItem ForwardConnection { get; init; }
        public ConnectionItem BackwardConnection { get; init; }
        public float TargetOffset { get; init; }
        public Rotation RotationDirection { get; init; }
        public Rotation AutoRotationDirection { get; init; }
        public Vector2 Target { get; init; }
    }
}
