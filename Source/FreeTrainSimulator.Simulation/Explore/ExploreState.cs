using System;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Simulation.Commanding.Operations;

namespace FreeTrainSimulator.Simulation.Explore
{
    /// <summary>Observable position and control state of the pilot locomotive.</summary>
    public sealed record ExploreState
    {
        public TimeSpan Clock { get; init; }
        public double Speed { get; init; }
        public int NodeIndex { get; init; }
        public int SectionIndex { get; init; }
        public double SectionOffset { get; init; }
        public TrackDirection Direction { get; init; }
        public DrivingControls Controls { get; init; }
        public bool AtTrackLimit { get; init; }
    }
}