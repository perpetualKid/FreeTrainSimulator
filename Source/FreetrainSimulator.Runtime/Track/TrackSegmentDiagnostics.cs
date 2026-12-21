using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Runtime.Track
{
    internal static partial class TrackSegmentDiagnostics
    {
        internal static void MissingTrackSection(int sectionId, int sectionIndex, int trackNodeIndex) =>
            LogMissingTrackSection(ApplicationSession.GetLogger(typeof(TrackSegmentBase)), sectionId, sectionIndex, trackNodeIndex);

        internal static void TrackSectionsNotConnected(int startTrackNodeIndex, int endTrackNodeIndex) =>
            LogTrackSectionsNotConnected(ApplicationSession.GetLogger(typeof(TrackSegmentPathBase<>)), startTrackNodeIndex, endTrackNodeIndex);

        internal static void SectionEndpointOffTrack(int trackNodeIndex) =>
            LogSectionEndpointOffTrack(ApplicationSession.GetLogger(typeof(TrackSegmentSectionBase<>)), trackNodeIndex);

        [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Track vector section {SectionId} not found in TrackSectionModel for section index {SectionIndex} in track node {TrackNodeIndex}.")]
        private static partial void LogMissingTrackSection(ILogger logger, int sectionId, int sectionIndex, int trackNodeIndex);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Start and end sections on track vector nodes {StartTrackNodeIndex} and {EndTrackNodeIndex} are not connected through the same junction node or at most one intermediary track node.")]
        private static partial void LogTrackSectionsNotConnected(ILogger logger, int startTrackNodeIndex, int endTrackNodeIndex);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Start or end point not on track for track vector node {TrackNodeIndex}. This will be shown as a straight line in the map view.")]
        private static partial void LogSectionEndpointOffTrack(ILogger logger, int trackNodeIndex);
    }
}