using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Track;

using MemoryPack;

namespace FreeTrainSimulator.Models.SaveState
{
    /// <summary>
    /// Serializable position of a traveller on the rail or road network.
    /// Properties must stay in declaration order for MemoryPack version tolerance.
    /// </summary>
    [MemoryPackable(GenerateType.VersionTolerant, SerializeLayout.Sequential)]
    public sealed partial record TrackTravellerSaveState
    {
        /// <summary>Zero-based node index into the rail or road <c>TrackDatabase.TrackNodes</c> array.</summary>
        public int TrackNodeIndex { get; init; }

        /// <summary>Zero-based index of the <see cref="VectorSectionNode"/> within the <see cref="VectorNode"/>.</summary>
        public int SectionIndex { get; init; }

        /// <summary>Offset in metres from the start of the section.</summary>
        public double SectionOffset { get; init; }

        /// <summary>Direction of travel at the time of the snapshot.</summary>
        public TrackDirection Direction { get; init; }

        /// <summary>Whether the traveller was on the rail or road database.</summary>
        public TrackDataBaseType TrackDataBaseType { get; init; }
    }
}
