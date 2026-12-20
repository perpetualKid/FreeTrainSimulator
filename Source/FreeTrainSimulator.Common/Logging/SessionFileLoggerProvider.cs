using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Common.Logging
{
    internal sealed class SessionFileLoggerProvider : ILoggerProvider, ISupportExternalScope
    {
        private readonly object gate = new object();
        private StreamWriter writer;
        private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
        private int minimumLevel = (int)LogLevel.Information;

        internal SessionFileLoggerProvider(string path)
        {
            writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
        }

        internal LogLevel MinimumLevel
        {
            set => Volatile.Write(ref minimumLevel, (int)value);
        }

        public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scopes = scopeProvider;

        private void Write(string entry)
        {
            lock (gate)
            {
                try
                {
                    writer?.WriteLine(entry);
                    writer?.Flush();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Dispose();
                    ApplicationSession.ReportStorageFailure("Session log write failed", error);
                }
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                StreamWriter current = writer;
                writer = null;
                try
                {
                    current?.Dispose();
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Debug.WriteLine(error);
                }
            }
        }

        private sealed class FileLogger(SessionFileLoggerProvider provider, string category) : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => provider.scopes.Push(state);

            public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None && (int)logLevel >= Volatile.Read(ref provider.minimumLevel);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (!IsEnabled(logLevel))
                    return;

                StringBuilder entry = new StringBuilder();
                entry.Append(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} [{logLevel}] {category}");
                if (eventId.Id != 0 || eventId.Name != null)
                    entry.Append(CultureInfo.InvariantCulture, $" ({eventId})");
                provider.scopes.ForEachScope(static (scope, output) => output.Append(" => ").Append(scope), entry);
                entry.Append(": ").Append(formatter(state, exception));
                if (exception != null)
                    entry.AppendLine().Append(exception);
                provider.Write(entry.ToString());
            }
        }
    }
}