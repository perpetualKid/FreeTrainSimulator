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
        internal enum Operation
        {
            ContentImport,
        }

        private readonly Lock sessionLogGate = new Lock();
        private readonly Lock importLogGate = new Lock();
        private readonly string importLogPath;
        private StreamWriter writer;
        private StreamWriter importWriter;
        private bool importLogUnavailable;
        private IExternalScopeProvider scopes = new LoggerExternalScopeProvider();
        private int minimumLevel = (int)LogLevel.Information;

        internal SessionFileLoggerProvider(string path)
        {
            writer = OpenWriter(path);
            importLogPath = Path.ChangeExtension(path, ".content-import.log");
        }

        private static StreamWriter OpenWriter(string path) => new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));

        internal LogLevel MinimumLevel
        {
            set => Volatile.Write(ref minimumLevel, (int)value);
        }

        public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => scopes = scopeProvider;

        internal IDisposable BeginImportFolderBuffer() => new ImportFolderBuffer(this);

        private void WriteSessionEntry(string entry)
        {
            lock (sessionLogGate)
                WriteEntry(ref writer, entry, appendLine: true, "Session log write failed");
        }

        private void WriteImport(string entry, bool appendLine)
        {
            lock (importLogGate)
            {
                if (!importLogUnavailable)
                {
                    try
                    {
                        importWriter ??= OpenWriter(importLogPath);
                        WriteEntry(ref importWriter, entry, appendLine, "Content import log write failed");
                        importLogUnavailable = importWriter == null;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        importLogUnavailable = true;
                        ApplicationSession.ReportStorageFailure("Could not open the content import log", error);
                    }
                }
            }
        }

        private static void WriteEntry(ref StreamWriter destination, string entry, bool appendLine, string failureMessage)
        {
            try
            {
                if (appendLine)
                    destination?.WriteLine(entry);
                else
                    destination?.Write(entry);
                destination?.Flush();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                CloseWriter(ref destination);
                ApplicationSession.ReportStorageFailure(failureMessage, error);
            }
        }

        public void Dispose()
        {
            lock (sessionLogGate)
                CloseWriter(ref writer);
            lock (importLogGate)
            {
                importLogUnavailable = true;
                CloseWriter(ref importWriter);
            }
        }

        private static void CloseWriter(ref StreamWriter destination)
        {
            StreamWriter current = destination;
            destination = null;
            try
            {
                current?.Dispose();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(error);
            }
        }

        private sealed class ImportFolderBuffer : IDisposable
        {
            private const int characterLimit = 64 * 1024;
            private readonly SessionFileLoggerProvider provider;
            private readonly IDisposable scope;
            private readonly Lock gate = new Lock();
            private readonly StringBuilder entries = new StringBuilder();
            private bool disposed;

            internal ImportFolderBuffer(SessionFileLoggerProvider provider)
            {
                this.provider = provider;
                scope = provider.scopes.Push(this);
            }

            internal void Append(string entry)
            {
                lock (gate)
                {
                    int maxEntryLength = characterLimit - Environment.NewLine.Length;
                    if (disposed || entry.Length > maxEntryLength)
                    {
                        Drain();
                        provider.WriteImport(entry, appendLine: true);
                        return;
                    }

                    if (entry.Length > maxEntryLength - entries.Length)
                        Drain();
                    entries.AppendLine(entry);
                }
            }

            private void Drain()
            {
                if (entries.Length == 0)
                    return;

                provider.WriteImport(entries.ToString(), appendLine: false);
                entries.Clear();
            }

            public void Dispose()
            {
                scope.Dispose();
                lock (gate)
                {
                    disposed = true;
                    Drain();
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
                entry.Append(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O} [{logLevel}]");
                int headerLength = entry.Length;
                bool contentImport = false;
                ImportFolderBuffer folderBuffer = null;
                provider.scopes.ForEachScope((scope, output) =>
                {
                    if (scope is Operation.ContentImport)
                        contentImport = true;
                    else if (scope is ImportFolderBuffer buffer)
                    {
                        contentImport = true;
                        folderBuffer = buffer;
                    }
                    else
                        output.Append(" => ").Append(scope);
                }, entry);
                string source = category;
                if (contentImport)
                {
                    ReadOnlySpan<char> name = category.AsSpan();
                    int genericArguments = name.IndexOf('[');
                    if (genericArguments >= 0)
                        name = name[..genericArguments];
                    source = name[(name.LastIndexOf('.') + 1)..].ToString();
                }
                if (eventId.Id != 0 || eventId.Name != null)
                    source = FormattableString.Invariant($"{source} ({eventId})");
                entry.Insert(headerLength, contentImport ? $" [{source}]" : " " + source);
                entry.Append(": ").Append(formatter(state, exception));
                if (exception != null)
                    entry.AppendLine().Append(exception);
                string text = entry.ToString();
                if (folderBuffer != null)
                    folderBuffer.Append(text);
                else if (contentImport)
                    provider.WriteImport(text, appendLine: true);
                else
                    provider.WriteSessionEntry(text);
            }
        }
    }
}