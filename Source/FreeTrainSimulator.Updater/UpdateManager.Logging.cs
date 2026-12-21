using System;

using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Updater
{
    public partial class UpdateManager
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(UpdateManager));

        [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Could not check for updates")]
        private static partial void LogUpdateCheckFailed(ILogger logger, Exception error);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not clean update directory '{Path}'")]
        private static partial void LogCleanDirectoryFailed(ILogger logger, string path, Exception error);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Deleting extra file {Path}")]
        private static partial void LogDeletingExtraFile(ILogger logger, string path);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Could not remove update source directory '{Path}'")]
        private static partial void LogRemoveSourceDirectoryFailed(ILogger logger, string path, Exception error);
    }
}