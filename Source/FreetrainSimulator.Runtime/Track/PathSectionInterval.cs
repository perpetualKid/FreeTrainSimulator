namespace FreeTrainSimulator.Runtime.Track
{
    /// <summary>An oriented portion of one placed rail section on a resolved path.</summary>
    public readonly record struct PathSectionInterval
    {
        public required int NodeIndex { get; init; }
        public required int SectionIndex { get; init; }
        public required double StartOffset { get; init; }
        public required double EndOffset { get; init; }
    }
}