using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator
{
    internal partial class TrackModelImportHandler
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(TrackModelImportHandler));

        [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Track database file not found: {FilePath}.")]
        private static partial void LogMissingTrackDatabase(ILogger logger, string filePath);

        [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Road database file not found: {FilePath}.")]
        private static partial void LogMissingRoadDatabase(ILogger logger, string filePath);

        [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "Non-consecutive track node indices found in track database {FilePath}.")]
        private static partial void LogNonConsecutiveNodeIndices(ILogger logger, string filePath);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Vector node #{NodeIndex} in track database {FilePath} has no vector sections.")]
        private static partial void LogEmptyVectorNode(ILogger logger, int nodeIndex, string filePath);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Vector node #{NodeIndex} section {SectionOffset} (section index {SectionIndex}) in track database {FilePath} not found.")]
        private static partial void LogMissingVectorSection(ILogger logger, int nodeIndex, int sectionOffset, int sectionIndex, string filePath);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Track shape #{ShapeIndex} not found for junction node {NodeIndex} in track database {FilePath}; cannot determine switch characteristics.")]
        private static partial void LogMissingJunctionShape(ILogger logger, int shapeIndex, int nodeIndex, string filePath);

        [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "Track {ItemType} #{ItemId} in track database {FilePath} has no valid location and references non-vector node #{NodeIndex}; preserving its index with an empty item.")]
        private static partial void LogTrackItemReferencesNonVectorNode(ILogger logger, string itemType, int itemId, string filePath, int nodeIndex);

        [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Track item {ItemType} #{ItemId} in track database {FilePath} is not supported.")]
        private static partial void LogUnsupportedTrackItem(ILogger logger, string itemType, int itemId, string filePath);

        [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Siding pair in track database {FilePath} has inconsistent names: source {SourceId} '{SourceName}', target {TargetId} '{TargetName}'. Using '{SelectedName}'.")]
        private static partial void LogInconsistentSidingNames(ILogger logger, string filePath, int sourceId, string sourceName, int targetId, string targetName, string selectedName);

        [LoggerMessage(EventId = 10, Level = LogLevel.Warning, Message = "Siding pair in track database {FilePath} has inconsistent links: source {SourceId} links to {SourceLink}, target {TargetId} links to {TargetLink}.")]
        private static partial void LogInconsistentSidingLinks(ILogger logger, string filePath, int sourceId, int sourceLink, int targetId, int targetLink);

        [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Matching siding items in track database {FilePath} by name '{SidingName}': source {SourceId} previously linked to {SourceLink}, target {TargetId} previously linked to {TargetLink}.")]
        private static partial void LogSidingPairMatchedByName(ILogger logger, string filePath, string sidingName, int sourceId, int sourceLink, int targetId, int targetLink);

        [LoggerMessage(EventId = 12, Level = LogLevel.Warning, Message = "Linked siding item {LinkedId} for siding item {ItemId} not found in track database {FilePath}.")]
        private static partial void LogLinkedSidingMissing(ILogger logger, int linkedId, int itemId, string filePath);

        [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "Platform pair in track database {FilePath} has inconsistent names: source {SourceId} '{SourceName}' at station '{SourceStation}', target {TargetId} '{TargetName}' at station '{TargetStation}'. Using '{SelectedName}'.")]
        private static partial void LogInconsistentPlatformNames(ILogger logger, string filePath, int sourceId, string sourceName, string sourceStation,
            int targetId, string targetName, string targetStation, string selectedName);

        [LoggerMessage(EventId = 14, Level = LogLevel.Warning, Message = "Platform pair in track database {FilePath} has inconsistent links: source {SourceId} links to {SourceLink}, target {TargetId} links to {TargetLink}.")]
        private static partial void LogInconsistentPlatformLinks(ILogger logger, string filePath, int sourceId, int sourceLink, int targetId, int targetLink);

        [LoggerMessage(EventId = 15, Level = LogLevel.Warning, Message = "Matching platform items in track database {FilePath} by name: source {SourceId} '{SourceName}' at station '{SourceStation}', target {TargetId} '{TargetName}' at station '{TargetStation}'.")]
        private static partial void LogPlatformPairMatchedByName(ILogger logger, string filePath, int sourceId, string sourceName, string sourceStation,
            int targetId, string targetName, string targetStation);

        [LoggerMessage(EventId = 16, Level = LogLevel.Warning, Message = "Linked platform item {LinkedId} for platform item {ItemId} not found in track database {FilePath}.")]
        private static partial void LogLinkedPlatformMissing(ILogger logger, int linkedId, int itemId, string filePath);
    }
}