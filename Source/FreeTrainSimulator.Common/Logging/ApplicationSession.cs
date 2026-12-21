using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Info;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FreeTrainSimulator.Common.Logging
{
    public sealed partial class ApplicationSession : IDisposable
    {
        private static readonly object sessionGate = new object();
        private readonly SessionFileLoggerProvider provider;
        private readonly SessionTraceListener listener;
        private int crashReported;
        private int countNativeDiagnostics;
        private bool disposing;

        public static ApplicationSession Current { get; private set; }
        public Guid Id { get; } = Guid.NewGuid();
        public string Folder { get; }
        public string LogPath { get; }
        public string CrashPath { get; private set; }
        public ILoggerFactory LoggerFactory { get; } = NullLoggerFactory.Instance;

        public static ILogger GetLogger(Type category)
        {
            ArgumentNullException.ThrowIfNull(category);
            lock (sessionGate)
            {
                ApplicationSession session = Current;
                if (session == null || session.disposing)
                    return NullLogger.Instance;
                ILogger logger = session.LoggerFactory.CreateLogger(category.FullName ?? category.Name);
                return Volatile.Read(ref session.countNativeDiagnostics) == 0 ? logger : new SessionCountingLogger(logger, session.listener);
            }
        }

        private ApplicationSession()
        {
            try
            {
                Folder = Path.Combine(RuntimeInfo.SessionsFolder, Id.ToString("N"));
                Directory.CreateDirectory(Folder);
                string path = Path.Combine(Folder, "session.log");
                provider = new SessionFileLoggerProvider(path);
                LogPath = path;
                LoggerFactory = new LoggerFactory([provider], new LoggerFilterOptions { MinLevel = LogLevel.Trace });
            }
            catch (Exception error) when (IsStorageFailure(error) || error is TypeInitializationException initializationError && IsStorageFailure(initializationError.InnerException))
            {
                ReportStorageFailure("Could not open the session log", error);
            }
            listener = new SessionTraceListener(LoggerFactory.CreateLogger("LegacyTrace"));
            Trace.Listeners.Add(listener);
            AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
            LogSessionStarted(LoggerFactory.CreateLogger<ApplicationSession>(), AppDomain.CurrentDomain.FriendlyName, VersionInfo.Version, Id);
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Started {Application} {Version}; session {SessionId}")]
        private static partial void LogSessionStarted(ILogger logger, string application, string version, Guid sessionId);

        public static ApplicationSession Start()
        {
            lock (sessionGate)
            {
                if (Current != null)
                    throw new InvalidOperationException("An application session is already running.");
                Current = new ApplicationSession();
                return Current;
            }
        }

        public static void Run(Action run)
        {
            using (ApplicationSession session = Start())
            {
                try
                {
                    run();
                }
                catch (Exception error)
                {
                    session.ReportCrash(error);
                    throw;
                }
            }
        }

        public static async Task RunAsync(Func<Task> run)
        {
            using (ApplicationSession session = Start())
            {
                try
                {
                    await run().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    session.ReportCrash(error);
                    throw;
                }
            }
        }

        public static async Task<T> RunAsync<T>(Func<Task<T>> run)
        {
            using (ApplicationSession session = Start())
            {
                try
                {
                    return await run().ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    session.ReportCrash(error);
                    throw;
                }
            }
        }

        public void SetLogLevel(TraceEventType level)
        {
            if (provider != null)
                provider.MinimumLevel = level == TraceEventType.Critical ? LogLevel.None : SessionTraceListener.ToLogLevel(level);
        }

        public void EnableDiagnosticCounting() => Volatile.Write(ref countNativeDiagnostics, 1);

        public int DiagnosticEventCount(TraceEventType level) => listener.EventCount(level);

        public void AddFileLogging(ILoggingBuilder builder)
        {
            if (provider != null)
                builder.AddProvider(provider);
        }

        public void ReportCrash(Exception error)
        {
            if (Interlocked.Exchange(ref crashReported, 1) != 0)
                return;

            string report = FormattableString.Invariant($"{DateTimeOffset.UtcNow:O} {AppDomain.CurrentDomain.FriendlyName} {VersionInfo.Version} ({VersionInfo.CodeVersion})\nSession: {Id:N}\nRuntime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}\nOS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n\n{error}");
            if (Folder != null && TryWriteCrash(Folder, report))
                return;
            _ = TryWriteCrash(Path.Combine(Path.GetTempPath(), "FreeTrainSimulator", Id.ToString("N")), report);
        }

        private static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

        private bool TryWriteCrash(string directory, string report)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, "crash.txt");
                File.WriteAllText(path, report);
                CrashPath = path;
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                ReportStorageFailure($"Could not write a crash report in '{directory}'", error);
                return false;
            }
        }

        internal static void ReportStorageFailure(string message, Exception error)
        {
            Debug.WriteLine($"{message}: {error}");
            try
            {
                Console.Error.WriteLine($"{message}: {error.Message}");
            }
            catch (IOException outputError)
            {
                Debug.WriteLine(outputError);
            }
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs args)
        {
            if (args.ExceptionObject is Exception error)
                ReportCrash(error);
        }

        public void Dispose()
        {
            lock (sessionGate)
            {
                if (Current != this || disposing)
                    return;
                disposing = true;
            }
            try
            {
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
                Trace.Listeners.Remove(listener);
                listener.Dispose();
                LoggerFactory.Dispose();
                provider?.Dispose();
            }
            finally
            {
                lock (sessionGate)
                    Current = null;
            }
        }
    }
}