using FreeTrainSimulator.Common;

namespace FreeTrainSimulator.Simulation.Explore
{
    /// <summary>Initial rail placement for an Explore run.</summary>
    public sealed record ExploreStart
    {
        public string PathId { get; init; }
        public required int NodeIndex { get; init; }
        public required int SectionIndex { get; init; }
        public required double SectionOffset { get; init; }
        public required TrackDirection Direction { get; init; }
    }
}