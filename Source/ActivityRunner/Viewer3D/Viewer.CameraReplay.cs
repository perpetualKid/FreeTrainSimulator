using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;

namespace Orts.ActivityRunner.Viewer3D
{
    public partial class Viewer
    {
        private bool restoringCamera;
        internal bool RestoringCamera => restoringCamera;
        private bool replayHasTracksidePlacements;
        internal bool ReplayDrivesTracksidePlacement => replayHasTracksidePlacements && Log.ReplayActive
            && !Log.CameraReplaySuspended && !Log.CameraHistoryOmitted;
        private bool recordedCabOccupancy;

        internal void CameraActivated(Camera camera)
        {
            if (Log.ReplayActive && !Log.CameraReplaySuspended && camera == AbovegroundCamera)
                AbovegroundCamera = null;
            if (Log.ReplayActive || Log.JournalTakeoverReady || restoringCamera)
                return;

            UpdateLiveCabOccupancy(camera);
            CameraReplayAction action = camera switch
            {
                CabCamera3D => CameraReplayAction.Cab3D,
                _ when camera == CabCamera => CameraReplayAction.Cab2D,
                _ when camera == FrontCamera => CameraReplayAction.Front,
                _ when camera == BackCamera => CameraReplayAction.Rear,
                _ when camera == TracksideCamera => CameraReplayAction.Trackside,
                _ when camera == SpecialTracksideCamera => CameraReplayAction.SpecialTrackside,
                _ when camera == PassengerCamera => CameraReplayAction.Passenger,
                _ when camera == BrakemanCamera => CameraReplayAction.Brakeman,
                _ when camera == HeadOutForwardCamera => CameraReplayAction.HeadOutFront,
                _ when camera == HeadOutBackCamera => CameraReplayAction.HeadOutRear,
                _ => CameraReplayAction.None,
            };
            if (action != CameraReplayAction.None)
                RecordCameraSelection(action);
        }

        private void UpdateLiveCabOccupancy(Camera camera)
        {
            bool insideCab = camera.Style is CameraStyle.Cab or CameraStyle.Cab3D;
            if (recordedCabOccupancy && Simulator.PlayerIsInCab == insideCab)
                return;
            Log.SetLiveCabOccupancy(insideCab);
            recordedCabOccupancy = true;
            RecordCameraSelection(insideCab ? CameraReplayAction.EnterCab : CameraReplayAction.LeaveCab);
        }

        private void FinishCameraReplayOverride()
        {
            if (!Log.CameraReplaySuspended)
                return;

            Log.CameraReplaySuspended = false;
            Log.RecordCameraActivity();
            if (Camera != null)
                UpdateLiveCabOccupancy(Camera);
        }

        private void RecordCameraSelection(CameraReplayAction action) => Log.RecordCameraOperation(Simulator.ClockTime,
            new CameraReplayRequest { Action = action, X = 0, Y = 0, Z = 0, Duration = 0 });

        private void ApplyCameraPresentation(object sender, CameraPresentationRequestedEventArgs e)
        {
            if (Log.CameraHistoryOmitted)
                return;

            CameraReplayRequest request = e.Request;
            Camera?.AdvanceCameraReplay(e.ClockTime);
            switch (request.Action)
            {
                case CameraReplayAction.Cab2D: CabCamera.Activate(); break;
                case CameraReplayAction.Cab3D: ThreeDimCabCamera.Activate(); break;
                case CameraReplayAction.Front: FrontCamera.Activate(); break;
                case CameraReplayAction.Rear: BackCamera.Activate(); break;
                case CameraReplayAction.Trackside: TracksideCamera.Activate(); break;
                case CameraReplayAction.SpecialTrackside: SpecialTracksideCamera.Activate(); break;
                case CameraReplayAction.Passenger: PassengerCamera.Activate(); break;
                case CameraReplayAction.Brakeman: BrakemanCamera.Activate(); break;
                case CameraReplayAction.HeadOutFront: HeadOutForwardCamera.Activate(); break;
                case CameraReplayAction.HeadOutRear: HeadOutBackCamera.Activate(); break;
                case CameraReplayAction.CreateFreeRoam: CreateFreeRoamViewpoint(); break;
                case CameraReplayAction.RecallFreeRoam:
                    if (FreeRoamCameraList.Count == 0)
                        throw new InvalidDataException("Replay cannot recall an unavailable free-roam viewpoint.");
                    ChangeToPreviousFreeRoamCamera();
                    break;
                case CameraReplayAction.EnableCab3D: ThreeDimCabCamera.Enabled = true; break;
                case CameraReplayAction.DisableCab3D: ThreeDimCabCamera.Enabled = false; break;
                case CameraReplayAction.Reset: Camera.Reset(); break;
                default: Camera.ApplyCameraReplay(request, e.ClockTime); break;
            }
        }
    }
}