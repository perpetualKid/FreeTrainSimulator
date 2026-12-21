using System.Globalization;

using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Menu
{
    public partial class MainForm
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(MainForm));

        [LoggerMessage(EventId = 1, Level = LogLevel.Trace, Message = "Could not load the menu culture")]
        private static partial void LogInvalidCulture(ILogger logger, CultureNotFoundException exception);
    }
}