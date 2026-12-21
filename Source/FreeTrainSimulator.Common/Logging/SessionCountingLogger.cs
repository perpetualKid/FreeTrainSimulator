using System;
using System.Diagnostics;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Common.Logging
{
    internal sealed class SessionCountingLogger(ILogger logger, SessionTraceListener counter) : ILogger
    {
        public IDisposable BeginScope<TState>(TState state) where TState : notnull => logger.BeginScope(state);

        // Generated events must reach Log for counting even when the file sink filters them out.
        public bool IsEnabled(LogLevel logLevel) => IsCounted(logLevel) || logger.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
        {
            if (IsCounted(logLevel))
            {
                counter.CountEvent(logLevel switch
                {
                    LogLevel.Critical => TraceEventType.Critical,
                    LogLevel.Error => TraceEventType.Error,
                    LogLevel.Warning => TraceEventType.Warning,
                    _ => TraceEventType.Information,
                });
            }

            if (logger.IsEnabled(logLevel))
                logger.Log(logLevel, eventId, state, exception, formatter);
        }

        private static bool IsCounted(LogLevel level) => level is LogLevel.Critical or LogLevel.Error or LogLevel.Warning or LogLevel.Information;
    }
}