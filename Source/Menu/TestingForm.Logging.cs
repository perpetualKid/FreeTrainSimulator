using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Menu
{
    public partial class TestingForm
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(TestingForm));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "{StandardError}")]
        private static partial void LogTestProcessStandardError(ILogger logger, string standardError);
    }
}