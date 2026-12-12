using System;

using FreeTrainSimulator.Common.Position;

using MemoryPack;

namespace Orts.Simulation.Commanding.Operations
{
    [MemoryPackable]
    public sealed partial record CameraReplayRequest
    {
        private const float MaximumStep = 1_000_000;

        public required CameraReplayAction Action { get; init; }
        public required float X { get; init; }
        public required float Y { get; init; }
        public required float Z { get; init; }
        public required double Duration { get; init; }
        public WorldLocation? Location { get; init; }
        public WorldLocation? TracksideAnchor { get; init; }

        internal bool IsValid(double clockTime)
        {
            if (!Enum.IsDefined(Action) || Action == CameraReplayAction.None
                || !float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z)
                || !double.IsFinite(Duration) || Duration < 0 || !double.IsFinite(clockTime + Duration))
                return false;

            if (Action == CameraReplayAction.TracksidePlacement)
                return Duration == 0 && X == 0 && Y == 0 && Z == 0
                    && Location.HasValue && IsValidLocation(Location.Value)
                    && TracksideAnchor.HasValue && IsValidLocation(TracksideAnchor.Value);
            if (Location.HasValue || TracksideAnchor.HasValue)
                return false;

            return Action switch
            {
                CameraReplayAction.RotatePitch or CameraReplayAction.RotateYaw or CameraReplayAction.MoveX or CameraReplayAction.MoveY
                    or CameraReplayAction.MoveZ or CameraReplayAction.TrackX or CameraReplayAction.TrackY or CameraReplayAction.TrackDistance => Y == 0 && Z == 0,
                CameraReplayAction.MouseRotate => Z == 0,
                CameraReplayAction.Translate => Duration == 0,
                CameraReplayAction.Cab2DScroll or CameraReplayAction.Cab2DPan or CameraReplayAction.TracksidePan
                    or CameraReplayAction.TracksideZoom => Duration == 0 && Math.Abs(X) <= MaximumStep && Y == 0 && Z == 0,
                CameraReplayAction.TracksideElevation => Duration == 0 && Math.Abs(X) <= MaximumStep && Math.Abs(Y) <= MathF.PI && Z == 0,
                CameraReplayAction.FieldOfView => Duration == 0 && X > 0 && X < 180 && Y == 0 && Z == 0,
                _ => Duration == 0 && X == 0 && Y == 0 && Z == 0,
            };
        }

        private static bool IsValidLocation(WorldLocation location) => Math.Abs(location.Location.X) <= WorldLocation.TileSize
            && Math.Abs(location.Location.Z) <= WorldLocation.TileSize && Math.Abs(location.Location.Y) <= MaximumStep;
    }
}