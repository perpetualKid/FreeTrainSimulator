using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Common.Logging
{
    internal sealed class SessionTraceListener(ILogger logger) : TraceListener
    {
        private readonly ConcurrentDictionary<TraceEventType, int> counts = new ConcurrentDictionary<TraceEventType, int>();

        internal int EventCount(TraceEventType level) => counts.TryGetValue(level, out int count) ? count : 0;

        internal void CountEvent(TraceEventType level) => counts.AddOrUpdate(level, 1, static (_, count) => count + 1);

        public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id, string message) =>
            Forward(eventType, id, message, null);

        public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id) =>
            Forward(eventType, id, string.Empty, null);

        public override void TraceEvent(TraceEventCache eventCache, string source, TraceEventType eventType, int id, string format, params object[] args) =>
            Forward(eventType, id, args?.Length > 0 ? string.Format(CultureInfo.InvariantCulture, format, args) : format, null);

        public override void Write(string message) => Forward(TraceEventType.Verbose, 0, message, null);

        public override void WriteLine(string message) => Write(message);

        public override void WriteLine(object o)
        {
            if (o is Exception error)
                Forward(TraceEventType.Error, 0, error.Message, error);
            else
                Write(o?.ToString());
        }

        private void Forward(TraceEventType eventType, int id, string message, Exception exception)
        {
            CountEvent(eventType);
            LogLevel logLevel = ToLogLevel(eventType);
            if (logger.IsEnabled(logLevel))
            {
                logger.Log(logLevel, new EventId(id), new LegacyTraceState(message), exception, static (state, _) => state.ToString());
            }
        }

        internal static LogLevel ToLogLevel(TraceEventType level) => level switch
        {
            TraceEventType.Critical => LogLevel.Critical,
            TraceEventType.Error => LogLevel.Error,
            TraceEventType.Warning => LogLevel.Warning,
            TraceEventType.Information => LogLevel.Information,
            TraceEventType.Verbose => LogLevel.Trace,
            _ => LogLevel.Debug,
        };

        private readonly struct LegacyTraceState(string message) : IReadOnlyList<KeyValuePair<string, object>>
        {
            public int Count => 2;

            public KeyValuePair<string, object> this[int index] => index switch
            {
                0 => new KeyValuePair<string, object>("LegacyMessage", message),
                1 => new KeyValuePair<string, object>("{OriginalFormat}", "{LegacyMessage}"),
                _ => throw new ArgumentOutOfRangeException(nameof(index)),
            };

            public override string ToString() => message ?? "(null)";

            public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
            {
                yield return this[0];
                yield return this[1];
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}