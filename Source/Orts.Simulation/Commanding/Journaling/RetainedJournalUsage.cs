namespace Orts.Simulation.Commanding.Journaling
{
    /// <summary>Committed totals for an in-process handoff; segment numbering on disk remains local.</summary>
    internal readonly struct RetainedJournalUsage
    {
        internal int PairCount { get; }
        internal int BatchCount { get; }
        internal int InputCount { get; }
        internal int StepCount { get; }

        internal RetainedJournalUsage(int pairCount, int batchCount, int inputCount, int stepCount)
        {
            PairCount = pairCount;
            BatchCount = batchCount;
            InputCount = inputCount;
            StepCount = stepCount;
        }
    }
}