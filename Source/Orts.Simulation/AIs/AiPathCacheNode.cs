using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;

using MemoryPack;

namespace Orts.Simulation.AIs
{
    [MemoryPackable]
    internal sealed partial record AiPathCacheNode
    {
        public TrainPathNodeType NodeType { get; init; }
        public int WaitTime { get; init; }
        public int WaitUntil { get; init; }
        public int NextMainNodeIndex { get; init; }
        public int NextMainTrackVectorNodeIndex { get; init; }
        public int NextSidingNodeIndex { get; init; }
        public int NextSidingTrackVectorNodeIndex { get; init; }
        public int JunctionIndex { get; init; }
        public bool FacingJunction { get; init; }
        public WorldLocation Location { get; init; }
        public int TrackNodeIndexHint { get; init; }
        public (int VectorIndex, TrackDirection Direction)? IncomingTrack { get; init; }
    }
}
