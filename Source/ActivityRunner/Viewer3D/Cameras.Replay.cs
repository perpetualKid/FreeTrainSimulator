using System;
using System.Collections.Generic;

using FreeTrainSimulator.Common.Input;

using Orts.Simulation.Commanding.Operations;

namespace Orts.ActivityRunner.Viewer3D
{
    public abstract partial class Camera
    {
        private CameraReplayRequest replayMotion;
        private double replayMotionEnd;
        private double replayMotionClock;

        internal bool HasActiveCameraGesture => CameraEventHandler.HasActiveGesture(viewer) || replayMotion != null;

        private protected void RecordCameraOperation(CameraReplayAction action, float x, float y, float z)
        {
            CameraEventHandler.InterruptGesture(viewer);
            viewer.CheckReplaying();
            RecordCameraOperation(viewer.Simulator.ClockTime, action, x, y, z, 0);
        }

        private void RecordCameraOperation(double clockTime, CameraReplayAction action, float x, float y, float z, double duration)
        {
            viewer.Log.RecordCameraOperation(clockTime, new CameraReplayRequest
            {
                Action = action,
                X = x,
                Y = y,
                Z = z,
                Duration = duration,
            });
        }

        private CameraReplayAction GetTimedReplayAction(UserCommand? command)
        {
            if (this is not RotatingCamera || this is CabCamera || this is TracksideCamera)
                return CameraReplayAction.None;

            return command switch
            {
                null => CameraReplayAction.MouseRotate,
                UserCommand.CameraRotateUp or UserCommand.CameraRotateDown when this is not InsideCamera3D => CameraReplayAction.RotatePitch,
                UserCommand.CameraRotateLeft or UserCommand.CameraRotateRight when this is not InsideCamera3D => CameraReplayAction.RotateYaw,
                UserCommand.CameraPanUp or UserCommand.CameraPanDown => this is TrackingCamera ? CameraReplayAction.TrackX
                    : this is FreeRoamCamera ? CameraReplayAction.MoveY : CameraReplayAction.RotatePitch,
                UserCommand.CameraPanLeft or UserCommand.CameraPanRight => this is TrackingCamera ? CameraReplayAction.TrackY
                    : this is FreeRoamCamera ? CameraReplayAction.MoveX : CameraReplayAction.RotateYaw,
                UserCommand.CameraZoomIn or UserCommand.CameraZoomOut when this is TrackingCamera => CameraReplayAction.TrackDistance,
                UserCommand.CameraZoomIn or UserCommand.CameraZoomOut when this is FreeRoamCamera => CameraReplayAction.MoveZ,
                _ => CameraReplayAction.None,
            };
        }

        private protected virtual (float X, float Y) GetCameraReplayTarget(CameraReplayAction action) => throw UnexpectedCameraAction(action);

        private protected virtual void StepCameraReplay(CameraReplayRequest request, float fraction) => throw UnexpectedCameraAction(request.Action);

        private static InvalidOperationException UnexpectedCameraAction(CameraReplayAction action) => new InvalidOperationException($"Camera replay action {action} does not apply to the current camera.");

        internal void ApplyCameraReplay(CameraReplayRequest request, double clockTime)
        {
            AdvanceCameraReplay(clockTime);
            switch (request.Action)
            {
                case CameraReplayAction.RotatePitch or CameraReplayAction.RotateYaw or CameraReplayAction.MouseRotate when this is RotatingCamera and not CabCamera and not TracksideCamera:
                case CameraReplayAction.MoveX or CameraReplayAction.MoveY or CameraReplayAction.MoveZ when this is FreeRoamCamera:
                case CameraReplayAction.TrackX or CameraReplayAction.TrackY or CameraReplayAction.TrackDistance when this is TrackingCamera:
                    if (replayMotion != null)
                        throw new InvalidOperationException("Overlapping camera replay intervals are not supported.");
                    if (request.Duration == 0)
                    {
                        StepCameraReplay(request, 1);
                    }
                    else
                    {
                        replayMotion = request;
                        replayMotionClock = clockTime;
                        replayMotionEnd = clockTime + request.Duration;
                    }
                    break;
                case CameraReplayAction.Translate when this is InsideCamera3D insideCamera:
                    insideCamera.MoveCameraXYZ(request.X, request.Y, request.Z);
                    break;
                case CameraReplayAction.Cab2DLetterbox or CameraReplayAction.Cab2DShiftLeft or CameraReplayAction.Cab2DShiftRight
                    or CameraReplayAction.Cab2DScroll or CameraReplayAction.Cab2DPan when this is CabCamera cab:
                    cab.ApplyCabViewInput(request.Action, request.X);
                    break;
                case CameraReplayAction.TracksidePan or CameraReplayAction.TracksideElevation or CameraReplayAction.TracksideZoom
                    when this is TracksideCamera trackside:
                    trackside.ApplyTracksideViewInput(request.Action, request.X, request.Y);
                    break;
                case CameraReplayAction.TracksidePlacement when this is TracksideCamera ordinaryTrackside and not SpecialTracksideCamera:
                    ordinaryTrackside.ApplyTracksidePlacement(request.Location.Value, request.TracksideAnchor.Value);
                    break;
                case CameraReplayAction.FirstCar or CameraReplayAction.LastCar or CameraReplayAction.PreviousCar or CameraReplayAction.NextCar:
                    NavigateCameraCars(request.Action);
                    break;
                case CameraReplayAction.BrowseForward when this is TrackingCamera forwardCamera:
                    forwardCamera.ToggleBrowseForwards();
                    break;
                case CameraReplayAction.BrowseBackward when this is TrackingCamera backwardCamera:
                    backwardCamera.ToggleBrowseBackwards();
                    break;
                case CameraReplayAction.FieldOfView:
                    FieldOfView = request.X;
                    ScreenChanged();
                    break;
                case CameraReplayAction.PassengerViewpoint when this is PassengerCamera passengerCamera:
                    if (passengerCamera.AttachedCar.PassengerViewpoints?.Count == 1)
                        passengerCamera.SwitchSideCameraCar(passengerCamera.AttachedCar);
                    else
                        passengerCamera.ChangePassengerViewPoint(passengerCamera.AttachedCar);
                    break;
                default:
                    throw UnexpectedCameraAction(request.Action);
            }
        }

        // The dispatcher may advance to an operation's timestamp before changing the active camera.
        internal void AdvanceCameraReplay(double clockTime)
        {
            if (replayMotion == null)
                return;
            if (viewer.Log.CameraReplaySuspended)
            {
                replayMotion = null;
                return;
            }

            if (clockTime >= replayMotionEnd)
            {
                StepCameraReplay(replayMotion, 1);
                replayMotion = null;
            }
            else if (clockTime > replayMotionClock)
            {
                float fraction = (float)((clockTime - replayMotionClock) / (replayMotionEnd - replayMotionClock));
                StepCameraReplay(replayMotion, fraction);
                replayMotionClock = clockTime;
            }
        }

        internal void CancelCameraReplayMotion() => replayMotion = null;

        internal bool HasCameraReplayMotion => replayMotion != null;

        internal void InvalidateLiveCameraGesture() => CameraEventHandler.InterruptGesture(viewer);

        private protected void NoteUnrecordedCameraInput()
        {
            viewer.CheckReplaying();
            InvalidateLiveCameraGesture();
            viewer.Log.RecordCameraActivity();
        }

        private void NavigateCameraCars(CameraReplayAction action)
        {
            if (this is TracksideCamera)
            {
                switch (action)
                {
                    case CameraReplayAction.FirstCar: CarFirst(); break;
                    case CameraReplayAction.LastCar: CarLast(); break;
                    case CameraReplayAction.PreviousCar: CarPrevious(); break;
                    case CameraReplayAction.NextCar: CarNext(); break;
                }
                return;
            }
            if (this is not AttachedCamera attachedCamera)
                throw UnexpectedCameraAction(action);

            switch (action)
            {
                case CameraReplayAction.FirstCar: attachedCamera.FirstCar(); break;
                case CameraReplayAction.LastCar: attachedCamera.LastCar(); break;
                case CameraReplayAction.PreviousCar: attachedCamera.PreviousCar(); break;
                case CameraReplayAction.NextCar: attachedCamera.NextCar(); break;
            }
        }

        private sealed partial class CameraEventHandler
        {
            private readonly HashSet<UserCommand?> heldGestures = new HashSet<UserCommand?>();
            private Camera gestureCamera;
            private CameraReplayAction gestureAction;
            private double gestureStart;
            private (float X, float Y) gestureInitialTarget;

            internal static bool HasActiveGesture(Viewer viewer) => handlers.TryGetValue(viewer, out CameraEventHandler handler) && handler.heldGestures.Count > 0;

            internal static void InterruptGesture(Viewer viewer)
            {
                if (handlers.TryGetValue(viewer, out CameraEventHandler handler) && handler.gestureAction != CameraReplayAction.None)
                {
                    viewer.Log.RecordCameraActivity();
                    handler.gestureAction = CameraReplayAction.None;
                }
            }

            private void BeginGesture(Camera camera, UserCommand? command)
            {
                CameraReplayAction action = camera.GetTimedReplayAction(command);
                if (action == CameraReplayAction.None)
                    return;

                camera.viewer.CheckReplaying();
                if (heldGestures.Count > 0)
                {
                    InterruptGesture(camera.viewer);
                    heldGestures.Add(command);
                    return;
                }

                heldGestures.Add(command);
                gestureCamera = camera;
                gestureAction = action;
                gestureStart = camera.viewer.Simulator.ClockTime;
                gestureInitialTarget = camera.GetCameraReplayTarget(action);
            }

            private void ValidateGestureStep(Camera camera, UserCommand? command)
            {
                if (camera.GetTimedReplayAction(command) == CameraReplayAction.None)
                    return;
                // A gesture can become visible without a matching press (e.g. after changing camera).
                if (camera != gestureCamera || !heldGestures.Contains(command))
                {
                    InterruptGesture(camera.viewer);
                    camera.viewer.Log.RecordCameraActivity();
                }
            }

            private void EndGesture(Camera camera, UserCommand? command)
            {
                if (!heldGestures.Contains(command))
                    return;
                if (camera != gestureCamera)
                    InterruptGesture(camera.viewer);
                heldGestures.Remove(command);
                if (heldGestures.Count != 0)
                    return;

                if (gestureAction != CameraReplayAction.None)
                {
                    (float x, float y) = camera.GetCameraReplayTarget(gestureAction);
                    double now = camera.viewer.Simulator.ClockTime;
                    if (now < gestureStart)
                        camera.viewer.Log.RecordCameraActivity();
                    else if ((x, y) != gestureInitialTarget)
                        camera.RecordCameraOperation(gestureStart, gestureAction, x, y, 0, now - gestureStart);
                }
                gestureCamera = null;
                gestureAction = CameraReplayAction.None;
            }
        }
    }

    public abstract partial class RotatingCamera
    {
        private protected override (float X, float Y) GetCameraReplayTarget(CameraReplayAction action) => action switch
        {
            CameraReplayAction.RotatePitch => (rotationXRadians, 0),
            CameraReplayAction.RotateYaw => (rotationYRadians, 0),
            CameraReplayAction.MouseRotate => (rotationXRadians, rotationYRadians),
            _ => base.GetCameraReplayTarget(action),
        };

        private protected override void StepCameraReplay(CameraReplayRequest request, float fraction)
        {
            switch (request.Action)
            {
                case CameraReplayAction.RotatePitch:
                    RotateDown((request.X - rotationXRadians) * fraction);
                    break;
                case CameraReplayAction.RotateYaw:
                    RotateRight((request.X - rotationYRadians) * fraction);
                    break;
                case CameraReplayAction.MouseRotate:
                    // Mouse drag directly adjusts both angles, without the keyboard pitch clamp.
                    rotationXRadians = fraction == 1 ? request.X : rotationXRadians + (request.X - rotationXRadians) * fraction;
                    rotationYRadians = fraction == 1 ? request.Y : rotationYRadians + (request.Y - rotationYRadians) * fraction;
                    RotateByMouseCommmandEnd();
                    break;
                default:
                    base.StepCameraReplay(request, fraction);
                    break;
            }
        }
    }

    public partial class FreeRoamCamera
    {
        private protected override (float X, float Y) GetCameraReplayTarget(CameraReplayAction action) => action switch
        {
            CameraReplayAction.MoveX => (xRadians, 0),
            CameraReplayAction.MoveY => (yRadians, 0),
            CameraReplayAction.MoveZ => (zRadians, 0),
            _ => base.GetCameraReplayTarget(action),
        };

        private protected override void StepCameraReplay(CameraReplayRequest request, float fraction)
        {
            switch (request.Action)
            {
                case CameraReplayAction.MoveX: PanRight((request.X - xRadians) * fraction); break;
                // The live clamp is per input step, not a limit on the accumulated target.
                case CameraReplayAction.MoveY:
                    float delta = (request.X - yRadians) * fraction;
                    yRadians += delta;
                    MoveCamera(0, delta, 0);
                    break;
                case CameraReplayAction.MoveZ: ZoomIn((request.X - zRadians) * fraction); break;
                default: base.StepCameraReplay(request, fraction); break;
            }
        }
    }

    public partial class TrackingCamera
    {
        private protected override (float X, float Y) GetCameraReplayTarget(CameraReplayAction action) => action switch
        {
            CameraReplayAction.TrackX => (positionXRadians, 0),
            CameraReplayAction.TrackY => (positionYRadians, 0),
            CameraReplayAction.TrackDistance => (positionDistance, 0),
            _ => base.GetCameraReplayTarget(action),
        };

        private protected override void StepCameraReplay(CameraReplayRequest request, float fraction)
        {
            switch (request.Action)
            {
                case CameraReplayAction.TrackX: PanUp((request.X - positionXRadians) * fraction); break;
                case CameraReplayAction.TrackY: PanRight((positionYRadians - request.X) * fraction); break;
                case CameraReplayAction.TrackDistance: ZoomIn((positionDistance - request.X) * fraction / positionDistance); break;
                default: base.StepCameraReplay(request, fraction); break;
            }
        }
    }
}
