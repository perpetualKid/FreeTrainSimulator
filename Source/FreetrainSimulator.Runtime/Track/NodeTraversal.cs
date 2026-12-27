using FreeTrainSimulator.Models.Track;

namespace FreeTrainSimulator.Runtime.Track
{
    /// <summary>One uninterrupted traversal of a placed vector node.</summary>
    public sealed record NodeTraversal
    {
        /// <summary>Owning physical vector node.</summary>
        public VectorNode Node { get; }
        /// <summary>Source offset along the vector, in metres.</summary>
        public double Start { get; }
        /// <summary>Target offset along the vector, in metres.</summary>
        public double End { get; internal init; }
        /// <summary>Cumulative distance at the source.</summary>
        public double Distance { get; }
        /// <summary>Traversal sequence separated by explicit reversals.</summary>
        public int DirectionSequence { get; }

        internal NodeTraversal(VectorNode node, double start, double end, double distance, int directionSequence)
        {
            Node = node;
            Start = start;
            End = end;
            Distance = distance;
            DirectionSequence = directionSequence;
        }
    }
}