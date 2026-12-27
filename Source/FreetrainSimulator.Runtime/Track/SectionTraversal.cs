namespace FreeTrainSimulator.Runtime.Track
{
    /// <summary>An oriented interval of placed section geometry.</summary>
    public sealed record SectionTraversal
    {
        /// <summary>Placed section geometry in the supplied world.</summary>
        public SectionGeometry Geometry { get; }
        /// <summary>Source offset in section order, in metres.</summary>
        public double StartOffset { get; }
        /// <summary>Target offset in section order, in metres.</summary>
        public double EndOffset { get; }
        /// <summary>Cumulative distance at the source.</summary>
        public double Distance { get; }

        internal SectionTraversal(SectionGeometry geometry, double startOffset, double endOffset, double distance)
        {
            Geometry = geometry;
            StartOffset = startOffset;
            EndOffset = endOffset;
            Distance = distance;
        }
    }
}