using System;

using FreeTrainSimulator.Common.Logging;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FreeTrainSimulator.Models.Imported.ImportHandler
{
    internal static class ImportLogging
    {
        internal static ILogger CreateLogger(Type category) =>
            ApplicationSession.Current?.LoggerFactory.CreateLogger(category.FullName) ?? NullLogger.Instance;
    }
}