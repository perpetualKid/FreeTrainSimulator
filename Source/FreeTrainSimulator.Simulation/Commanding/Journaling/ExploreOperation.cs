using System;

using FreeTrainSimulator.Simulation.Commanding.Operations;

namespace FreeTrainSimulator.Simulation.Commanding.Journaling
{
    /// <summary>An applied control change or a simulation step. Array order breaks same-clock ties.</summary>
    public sealed record ExploreOperation
    {
        public required TimeSpan Clock { get; init; }
        public DrivingControls? Controls { get; init; }
        public TimeSpan? StepDuration { get; init; }
    }
}