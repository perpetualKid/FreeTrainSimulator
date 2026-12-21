using System;

using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Menu
{
    public partial class ImportExportSaveForm
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(ImportExportSaveForm));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Checkpoint save-pack export exited with {ExitCode}: {Diagnostic}")]
        private static partial void LogCheckpointExportFailed(ILogger logger, int exitCode, string diagnostic);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Could not start checkpoint save-pack export")]
        private static partial void LogCheckpointExportStartFailed(ILogger logger, Exception error);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Save pack transfer failed")]
        private static partial void LogSavePackTransferFailed(ILogger logger, Exception error);
    }
}