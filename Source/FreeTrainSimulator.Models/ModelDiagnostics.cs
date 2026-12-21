using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Models
{
    // Keep generated logging members separate from the model records and their serializers.
    internal static partial class ModelDiagnostics
    {
        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Parent initialization for {ModelType} is not supported")]
        internal static partial void LogUnsupportedParent(ILogger logger, string modelType);

        [LoggerMessage(EventId = 2, Level = LogLevel.Trace, Message = "{Line}")]
        internal static partial void LogSettingsLine(ILogger logger, string line);
    }
}