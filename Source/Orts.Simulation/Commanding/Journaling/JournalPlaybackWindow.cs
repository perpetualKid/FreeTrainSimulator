namespace Orts.Simulation.Commanding.Journaling
{
    internal sealed record JournalPlaybackWindow
    {
        public required JournalPlaybackPosition Start { get; init; }
        public required JournalPlaybackPosition End { get; init; }
        public double? StartJournalTime { get; init; }
        public double? EndJournalTime { get; init; }
        public required double EndClock { get; init; }
    }
}
