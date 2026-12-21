using System;

using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Menu
{
    public partial class ResumeForm
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(ResumeForm));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Could not check for interrupted save moves")]
        private static partial void LogInterruptedSaveCheckFailed(ILogger logger, Exception error);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not list local checkpoint replay profiles")]
        private static partial void LogCheckpointReplayProfilesFailed(ILogger logger, Exception error);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Could not list deleted saves")]
        private static partial void LogListDeletedSavesFailed(ILogger logger, Exception error);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "Could not {Operation} save '{SavePath}'")]
        private static partial void LogSaveMoveFailed(ILogger logger, string operation, string savePath, Exception error);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "Could not read recovery sessions in '{Folder}'")]
        private static partial void LogReadRecoverySessionsFailed(ILogger logger, string folder, Exception error);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Could not discover saved checkpoints")]
        private static partial void LogDiscoverSavedCheckpointsFailed(ILogger logger, Exception error);
    }
}