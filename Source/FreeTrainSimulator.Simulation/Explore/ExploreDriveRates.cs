using FreeTrainSimulator.Common.Calc;

namespace FreeTrainSimulator.Simulation.Explore
{
    /// <summary>Full-demand rates in metres per second squared for the bounded Explore motion model.</summary>
    public sealed record ExploreDriveRates
    {
        public required double TractionAcceleration { get; init; }
        public required double BrakeDeceleration { get; init; }

        internal bool Valid => TractionAcceleration.IsFinitePositive() && BrakeDeceleration.IsFinitePositive();
    }
}