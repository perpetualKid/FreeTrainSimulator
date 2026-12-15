namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Committed totals for an in-process handoff; segment numbering on disk remains local.</summary>
    internal sealed record RetainedJournalUsage
    {
        internal static RetainedJournalUsage Empty { get; } = new RetainedJournalUsage
        {
            PairCount = 0,
            BatchCount = 0,
            InputCount = 0,
            StepCount = 0,
        };

        internal required int PairCount { get; init; }
        internal required int BatchCount { get; init; }
        internal required int InputCount { get; init; }
        internal required int StepCount { get; init; }
    }
}