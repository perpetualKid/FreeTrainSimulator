using FreeTrainSimulator.Models.Track;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Graphics.MapView.Widgets
{
    internal static partial class MapWidgetDiagnostics
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Track item type {ItemType} is not supported in the {DatabaseType} database.")]
        internal static partial void LogUnsupportedTrackItemType(ILogger logger, string itemType, TrackDataBaseType databaseType);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Platform items {StartItemId} and {EndItemId} could not be linked for track nodes {StartNodeId} and {EndNodeId}. This may indicate inconsistent route data.")]
        internal static partial void LogPlatformLinkFailure(ILogger logger, int startItemId, int endItemId, int startNodeId, int endNodeId);

        [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Platform item pair not found for source {SourceId} and target {TargetId}.")]
        internal static partial void LogMissingPlatformPair(ILogger logger, int sourceId, int targetId);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Siding items {StartItemId} and {EndItemId} could not be linked for track nodes {StartNodeId} and {EndNodeId}. This may indicate inconsistent route data.")]
        internal static partial void LogSidingLinkFailure(ILogger logger, int startItemId, int endItemId, int startNodeId, int endNodeId);

        [LoggerMessage(EventId = 5, Level = LogLevel.Error, Message = "Siding item pair not found for source {SourceId} and target {TargetId}.")]
        internal static partial void LogMissingSidingPair(ILogger logger, int sourceId, int targetId);
    }
}