using System.Collections.Immutable;

namespace FreeTrainSimulator.Runtime.Track
{
    /// <summary>Ordered physical section intervals and vector occurrences along the resolved main traversal.</summary>
    public sealed class PathTraversal
    {
        /// <summary>Section intervals in travel order.</summary>
        public ImmutableArray<SectionTraversal> Sections { get; }

        /// <summary>Vector occurrences in travel order, including repeat visits.</summary>
        public ImmutableArray<NodeTraversal> Nodes { get; }

        /// <summary>Total traversal length in metres.</summary>
        public double Length { get; }

        internal PathTraversal(ImmutableArray<SectionTraversal> sections, ImmutableArray<NodeTraversal> nodes, double length)
        {
            Sections = sections;
            Nodes = nodes;
            Length = length;
        }
    }
}