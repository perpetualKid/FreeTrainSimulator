using System;

namespace Orts.Simulation.Commanding.Operations
{
    public sealed class CameraPresentationRequestedEventArgs : EventArgs
    {
        public CameraReplayRequest Request { get; }
        public double ClockTime { get; }

        public CameraPresentationRequestedEventArgs(CameraReplayRequest request, double clockTime)
        {
            Request = request;
            ClockTime = clockTime;
        }
    }
}