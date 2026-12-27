using FreeTrainSimulator.Common;

namespace FreeTrainSimulator.Simulation.Explore
{
    /// <summary>Initial rail placement and full-control acceleration rates for one pilot locomotive.</summary>
    public sealed record ExploreStart
    {
        public string PathId { get; init; }
        public required int NodeIndex { get; init; }
        public required int SectionIndex { get; init; }
        public required double SectionOffset { get; init; }
        public required TrackDirection Direction { get; init; }
        public required double TractionAcceleration { get; init; }
        public required double BrakeDeceleration { get; init; }
    }
}