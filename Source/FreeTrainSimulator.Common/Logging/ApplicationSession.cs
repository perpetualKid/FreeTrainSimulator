using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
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
        [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Lowercase is the log filename convention, not a string comparison key.")]
        private readonly string applicationName = (Assembly.GetEntryAssembly()?.GetName().Name ?? "application").ToLowerInvariant();

        public static ApplicationSession Current { get; private set; }
        public Guid SessionId { get; } = Guid.NewGuid();
        public int LaunchId { get; }
        public int? ParentLaunchId { get; }
        public Guid RecoveryRunId { get; } = Guid.NewGuid();
        public string Folder { get; }
        public string LogPath { get; }
        public string CrashPath { get; private set; }
        public ILoggerFactory LoggerFactory { get; } = NullLoggerFactory.Instance;

        /// <summary>Returns the current launch's recovery run ID and its parent folder, or a new ID under the sessions root when no launch is active.</summary>
        public static (Guid RunId, string ParentFolder) GetRecoveryRunLocation()
        {
            ApplicationSession session = Current;
            return (session?.RecoveryRunId ?? Guid.NewGuid(), session?.Folder ?? RuntimeInfo.SessionsFolder);
        }

        /// <summary>Routes diagnostics for the current import operation to the launch's content-import log.</summary>
        public static IDisposable BeginContentImportLogging() => GetLogger(typeof(ApplicationSession)).BeginScope(SessionFileLoggerProvider.Operation.ContentImport);

        /// <summary>Buffers diagnostics for one import folder and drains them when the scope ends.</summary>
        public static IDisposable BeginContentImportFolderLogging()
        {
            lock (sessionGate)
            {
                ApplicationSession session = Current;
                if (session == null || session.disposing)
                    return null;
                return session.provider?.BeginImportFolderBuffer();
            }
        }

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
                string root = RuntimeInfo.SessionsFolder;
                (SessionId, string name, ParentLaunchId) = SessionLaunchStorage.SelectSession(root);
                Folder = Path.Combine(root, name);
                Directory.CreateDirectory(Folder);
                LaunchId = SessionLaunchStorage.ReserveLaunch(Folder);
                string path = Path.Combine(Folder, LogFileStem + ".log");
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
            ILogger logger = LoggerFactory.CreateLogger<ApplicationSession>();
            if (logger.IsEnabled(LogLevel.Information))
                LogSessionStarted(logger, AppDomain.CurrentDomain.FriendlyName, VersionInfo.Version, SessionId, LaunchId, ParentLaunchId);
        }

        private string LogFileStem => LaunchId > 0 ? FormattableString.Invariant($"{applicationName}-{LaunchId:D3}") : $"{applicationName}-{RecoveryRunId:N}";

        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Started {Application} {Version}; session {SessionId}, launch {LaunchId}, parent launch {ParentLaunchId}")]
        private static partial void LogSessionStarted(ILogger logger, string application, string version, Guid sessionId, int launchId, int? parentLaunchId);

        /// <summary>Passes the current session to a participating child process started without shell execution.</summary>
        public static void ConfigureChildProcess(ProcessStartInfo startInfo)
        {
            ArgumentNullException.ThrowIfNull(startInfo);
            ApplicationSession session = Current;
            if (session?.LaunchId > 0)
            {
                startInfo.Environment[RuntimeInfo.UserDataFolderEnvironmentVariable] = RuntimeInfo.UserDataFolder;
                SessionLaunchStorage.SetChildSession(startInfo, Path.GetFileName(session.Folder), session.LaunchId);
            }
        }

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
            ArgumentNullException.ThrowIfNull(run);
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
            ArgumentNullException.ThrowIfNull(run);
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
            ArgumentNullException.ThrowIfNull(run);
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
            provider?.MinimumLevel = level == TraceEventType.Critical ? LogLevel.None : SessionTraceListener.ToLogLevel(level);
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

            string report = FormattableString.Invariant($"{DateTimeOffset.UtcNow:O} {AppDomain.CurrentDomain.FriendlyName} {VersionInfo.Version} ({VersionInfo.CodeVersion})\nSession: {SessionId:N}\nLaunch: {LaunchId:D3}\nParent launch: {ParentLaunchId:D3}\nRuntime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}\nOS: {System.Runtime.InteropServices.RuntimeInformation.OSDescription}\n\n{error}");
            if (Folder != null && TryWriteCrash(Folder, report))
                return;
            _ = TryWriteCrash(Path.Combine(Path.GetTempPath(), "FreeTrainSimulator", SessionId.ToString("N")), report);
        }

        private static bool IsStorageFailure(Exception error) => error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

        private bool TryWriteCrash(string directory, string report)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, LogFileStem + ".crash.txt");
                using (StreamWriter writer = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)))
                {
                    writer.Write(report);
                }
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