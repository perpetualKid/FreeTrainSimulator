using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Imported.ImportHandler.TrainSimulator;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Shim;

using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Tests.FreeTrainSimulator.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task RouteImportLogsBlankRouteIdWithoutSubstitutingFilenameAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RouteImportLogsBlankRouteIdWithoutSubstitutingFilenameAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            string contentRoot = Path.Combine(RuntimeInfo.UserDataFolder, "LegacyContent");
            string routeDirectory = Path.Combine(contentRoot, "Routes", "RouteFolder");
            Directory.CreateDirectory(routeDirectory);
            string routeFile = Path.Combine(routeDirectory, "RouteDefinition.trk");
            await File.WriteAllTextAsync(routeFile, """
                SIMISA@@@@@@@@@@JINX0r0t______
                Tr_RouteFile ( RouteID ( " " ) Name ( Test ) Description ( Test ) FileName ( Database ) RouteStart ( 0 0 0 0 )
                    Environment (
                        SpringClear ( clear.env ) SpringRain ( rain.env ) SpringSnow ( snow.env )
                        SummerClear ( clear.env ) SummerRain ( rain.env ) SummerSnow ( snow.env )
                        AutumnClear ( clear.env ) AutumnRain ( rain.env ) AutumnSnow ( snow.env )
                        WinterClear ( clear.env ) WinterRain ( rain.env ) WinterSnow ( snow.env )
                    )
                )
                """, token).ConfigureAwait(false);

            string importLogPath;
            using (ApplicationSession session = ApplicationSession.Start())
            {
                importLogPath = Path.ChangeExtension(session.LogPath, ".content-import.log");
                FolderModel folder = new FolderModel("LegacyContent", contentRoot, new ContentModel());
                using (ApplicationSession.BeginContentImportLogging())
                using (ApplicationSession.BeginContentImportFolderLogging())
                {
                    ImmutableArray<RouteModelHeader> routes = await RouteModelImportHandler.ExpandRouteModels(folder, token).ConfigureAwait(false);
                    Assert.IsEmpty(routes);
                }
            }

            string log = await File.ReadAllTextAsync(importLogPath, token).ConfigureAwait(false);
            Assert.Contains($"Skipping MSTS route definition '{routeFile}': RouteID is blank.", log);
        }

        [TestMethod]
        public async Task ParallelImportFoldersDrainInSeparateBlocksAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ParallelImportFoldersDrainInSeparateBlocksAsync), [], TestContext).ConfigureAwait(false))
                return;

            using (ApplicationSession session = ApplicationSession.Start())
            {
                string importPath = Path.ChangeExtension(session.LogPath, ".content-import.log");
                TaskCompletionSource firstReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource secondReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource finishFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource finishSecond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task first = WriteFolderAsync("First", firstReady, finishFirst.Task);
                Task second = WriteFolderAsync("Second", secondReady, finishSecond.Task);
                try
                {
                    await Task.WhenAll(firstReady.Task, secondReady.Task).WaitAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.IsFalse(File.Exists(importPath));
                    finishSecond.SetResult();
                    await second.ConfigureAwait(false);
                    string secondBlock = await ReadLiveLogAsync(importPath).ConfigureAwait(false);
                    Assert.Contains("Import folder=Second", secondBlock);
                    Assert.DoesNotContain("Import folder=First", secondBlock);
                }
                finally
                {
                    finishFirst.TrySetResult();
                    finishSecond.TrySetResult();
                    await Task.WhenAll(first, second).ConfigureAwait(false);
                }

                string[] lines = (await ReadLiveLogAsync(importPath).ConfigureAwait(false)).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
                Assert.HasCount(8, lines);
                Assert.IsTrue(lines.Take(4).All(line => line.Contains("Import folder=Second", StringComparison.Ordinal)));
                Assert.IsTrue(lines.Skip(4).All(line => line.Contains("Import folder=First", StringComparison.Ordinal)));
                for (int route = 0; route < 4; route++)
                    Assert.HasCount(2, lines.Where(line => line.EndsWith($"=> Import route={route}: Parallel route warning", StringComparison.Ordinal)));

                async Task WriteFolderAsync(string name, TaskCompletionSource ready, Task finish)
                {
                    ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                    using (ContentModelConverter.BeginFolderScope(logger, name))
                    {
                        using (ApplicationSession.BeginContentImportFolderLogging())
                        {
                            try
                            {
                                await Parallel.ForAsync(0, 4, TestContext.CancellationToken, (route, _) =>
                                {
                                    using (ContentModelConverter.BeginRouteScope(logger, route.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                                        Trace.TraceWarning("Parallel route warning");
                                    return ValueTask.CompletedTask;
                                }).ConfigureAwait(false);
                            }
                            finally
                            {
                                ready.SetResult();
                            }
                            await finish.ConfigureAwait(false);
                        }
                    }
                }
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ImportFolderDrainsOnUnwindAsync(bool cancel)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ImportFolderDrainsOnUnwindAsync), [cancel], TestContext).ConfigureAwait(false))
                return;

            using (ApplicationSession session = ApplicationSession.Start())
            {
                string importPath = Path.ChangeExtension(session.LogPath, ".content-import.log");
                using (CancellationTokenSource cancellation = new CancellationTokenSource())
                {
                    Exception failure = cancel ? new OperationCanceledException(cancellation.Token) : new InvalidOperationException("Import folder fault");
                    Exception observed = Assert.Throws<Exception>(() =>
                    {
                        using (ApplicationSession.BeginContentImportFolderLogging())
                        {
                            Trace.TraceWarning("Before folder unwind");
                            Assert.IsFalse(File.Exists(importPath));
                            if (cancel)
                                cancellation.Cancel();
                            throw failure;
                        }
                    });
                    Assert.AreSame(failure, observed);
                }
                Assert.Contains("Before folder unwind", await ReadLiveLogAsync(importPath).ConfigureAwait(false));
            }
        }

        [TestMethod]
        public async Task ImportFolderBufferDrainsBeforeOverflowAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ImportFolderBufferDrainsBeforeOverflowAsync), [], TestContext).ConfigureAwait(false))
                return;

            using (ApplicationSession session = ApplicationSession.Start())
            {
                string importPath = Path.ChangeExtension(session.LogPath, ".content-import.log");
                string message = new string('x', 40 * 1024);
                using (ApplicationSession.BeginContentImportFolderLogging())
                {
                    Trace.TraceWarning("First {0}", message);
                    Assert.IsFalse(File.Exists(importPath));
                    Trace.TraceWarning("Second {0}", message);
                    string firstBlock = await ReadLiveLogAsync(importPath).ConfigureAwait(false);
                    Assert.Contains("First " + message, firstBlock);
                    Assert.DoesNotContain("Second ", firstBlock);
                    string oversized = new string('y', 64 * 1024);
                    Trace.TraceWarning("Oversized {0}", oversized);
                    string overflowBlocks = await ReadLiveLogAsync(importPath).ConfigureAwait(false);
                    Assert.Contains("Second " + message + Environment.NewLine, overflowBlocks);
                    Assert.EndsWith("Oversized " + oversized + Environment.NewLine, overflowBlocks);
                    Trace.TraceWarning("After oversized entry");
                    Assert.DoesNotContain("After oversized entry", await ReadLiveLogAsync(importPath).ConfigureAwait(false));
                }
                Assert.Contains("After oversized entry", await ReadLiveLogAsync(importPath).ConfigureAwait(false));
            }
        }

        [TestMethod]
        public async Task UnavailableImportLogDoesNotPreventSessionExceptionLoggingAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(UnavailableImportLogDoesNotPreventSessionExceptionLoggingAsync), [], TestContext).ConfigureAwait(false))
                return;

            using (ApplicationSession session = ApplicationSession.Start())
            {
                string importPath = Path.ChangeExtension(session.LogPath, ".content-import.log");
                Directory.CreateDirectory(importPath);
                ILogger logger = ApplicationSession.GetLogger(typeof(NativeReplaySchedulerTests));
                try
                {
                    using (ApplicationSession.BeginContentImportLogging())
                    {
                        using (ApplicationSession.BeginContentImportFolderLogging())
                        {
                            Trace.TraceWarning("Cannot persist this import entry");
                            throw new InvalidOperationException("Original folder failure");
                        }
                    }
                }
                catch (InvalidOperationException failure)
                {
                    logger.Log(LogLevel.Error, default, "Content import failed", failure, static (message, _) => message);
                }

                string log = await ReadLiveLogAsync(session.LogPath).ConfigureAwait(false);
                Assert.Contains("System.InvalidOperationException: Original folder failure", log);
                Assert.Contains("at Tests.FreeTrainSimulator.Commanding.NativeReplaySchedulerTests.UnavailableImportLogDoesNotPreventSessionExceptionLoggingAsync", log);
                Assert.DoesNotContain("Cannot persist this import entry", log);
            }
        }

        private async Task<string> ReadLiveLogAsync(string path)
        {
            using (StreamReader reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
            {
                return await reader.ReadToEndAsync(TestContext.CancellationToken).ConfigureAwait(false);
            }
        }

        [TestMethod]
        public async Task ContentImportScopeRoutesOnlyImportDiagnosticsToCompanionLogAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ContentImportScopeRoutesOnlyImportDiagnosticsToCompanionLogAsync), [], TestContext).ConfigureAwait(false))
                return;

            using (ApplicationSession session = ApplicationSession.Start())
            {
                string importLogPath = Path.ChangeExtension(session.LogPath, ".content-import.log");
                Assert.IsFalse(File.Exists(importLogPath));
                ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                TaskCompletionSource importEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource resumeImport = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                Task import = WriteImportMessagesAsync();
                await importEntered.Task.ConfigureAwait(false);
                Trace.TraceWarning("Menu warning during import");
                resumeImport.SetResult();
                await import.ConfigureAwait(false);
                Trace.TraceWarning("Menu warning after import");

                string importLog = await ReadLiveLogAsync(importLogPath).ConfigureAwait(false);
                string menuLog = await ReadLiveLogAsync(session.LogPath).ConfigureAwait(false);
                Assert.Contains("[Warning] [ContentModelConverter (ImportWarning)] => Import folder=TestFolder => Import route=TestRoute: Scoped import warning", importLog);
                Assert.Contains("[Warning] [LegacyTrace] => Import folder=TestFolder => Import route=TestRoute: Legacy import warning", importLog);
                Assert.DoesNotContain("Menu warning", importLog);
                Assert.Contains("Menu warning during import", menuLog);
                Assert.Contains("Menu warning after import", menuLog);
                Assert.DoesNotContain("import warning", menuLog);

                async Task WriteImportMessagesAsync()
                {
                    using (ApplicationSession.BeginContentImportLogging())
                    {
                        using (ContentModelConverter.BeginFolderScope(logger, "TestFolder"))
                        {
                            using (ContentModelConverter.BeginRouteScope(logger, "TestRoute"))
                            {
                                importEntered.SetResult();
                                await resumeImport.Task.ConfigureAwait(false);
                                logger.Log(LogLevel.Warning, new EventId(1, "ImportWarning"), "Scoped import warning", null, static (message, _) => message);
                                Trace.TraceWarning("Legacy import warning");
                            }
                        }
                    }
                }
            }
        }

        [TestMethod]
        public async Task SessionRunMethodsRejectNullCallbacksBeforeCreatingSessionAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SessionRunMethodsRejectNullCallbacksBeforeCreatingSessionAsync), [], TestContext).ConfigureAwait(false))
                return;

            Assert.IsTrue(NativeTestIsolation.IsWorkerProcess);
            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);

            Assert.AreEqual("run", Assert.ThrowsExactly<ArgumentNullException>(() => ApplicationSession.Run(null)).ParamName);
            ArgumentNullException asyncError = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ApplicationSession.RunAsync(null)).ConfigureAwait(false);
            Assert.AreEqual("run", asyncError.ParamName);
            ArgumentNullException resultError = await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => ApplicationSession.RunAsync<int>(null)).ConfigureAwait(false);
            Assert.AreEqual("run", resultError.ParamName);
            Assert.IsFalse(Directory.Exists(RuntimeInfo.SessionsFolder));
        }

        private static readonly string[] expectedArray0 = new[] { "Route, Activity, Passed, Errors, Warnings, Infos, Load Time, FPS", "Route,First,Yes,0,0,0,1.0,40.0", "Route,Second,No,1,0,0,2.0,30.0" };

        [TestMethod]
        public async Task RecoveryRunLocationUsesCurrentLaunchOrFreshFallbackAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RecoveryRunLocationUsesCurrentLaunchOrFreshFallbackAsync), [], TestContext).ConfigureAwait(false))
                return;

            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            (Guid firstRunId, string firstParent) = ApplicationSession.GetRecoveryRunLocation();
            Assert.AreNotEqual(Guid.Empty, firstRunId);
            Assert.AreEqual(RuntimeInfo.SessionsFolder, firstParent);
            Assert.IsFalse(Directory.Exists(firstParent));

            using (ApplicationSession session = ApplicationSession.Start())
            {
                (Guid runId, string parentFolder) = ApplicationSession.GetRecoveryRunLocation();
                Assert.AreEqual(session.RecoveryRunId, runId);
                Assert.AreNotEqual(session.SessionId, runId);
                Assert.AreEqual(session.Folder, parentFolder);
                Assert.AreEqual((runId, parentFolder), ApplicationSession.GetRecoveryRunLocation());
            }

            (Guid nextRunId, string nextParent) = ApplicationSession.GetRecoveryRunLocation();
            Assert.AreNotEqual(firstRunId, nextRunId);
            Assert.AreEqual(firstParent, nextParent);
        }

        [TestMethod]
        [CICondition(ConditionMode.Exclude, IgnoreMessage = "The fresh-process verifier smoke test runs only in local development.")]
        public async Task SessionNumbersAreUniqueAcrossConcurrentChildProcessesAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SessionNumbersAreUniqueAcrossConcurrentChildProcessesAsync), [], TestContext).ConfigureAwait(false))
                return;

            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            string executable = ResolveVerifierExecutable();
            CancellationToken token = TestContext.CancellationToken;
            string[] arguments = ["--help"];

            string folder;
            using (ApplicationSession session = ApplicationSession.Start())
            {
                folder = session.Folder;
                Assert.MatchesRegex(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2}Z_[0-9a-f]{32}$", Path.GetFileName(folder));
                Assert.IsTrue(SessionFolderName.TryGetSessionId(Path.GetFileName(folder), out Guid folderId));
                Assert.AreEqual(session.SessionId, folderId);
                Assert.AreEqual(1, session.LaunchId);
                Assert.IsNull(session.ParentLaunchId);

                VerifierProcessResult[] children = await Task.WhenAll(
                    RunVerifierProcessAsync(executable, folder, arguments, token),
                    RunVerifierProcessAsync(executable, folder, arguments, token)).ConfigureAwait(false);
                foreach (VerifierProcessResult child in children)
                    Assert.AreEqual(0, child.ExitCode, child.StandardError);

                string secondLog = await File.ReadAllTextAsync(Path.Combine(folder, "simulatorverifier-002.log"), token).ConfigureAwait(false);
                string thirdLog = await File.ReadAllTextAsync(Path.Combine(folder, "simulatorverifier-003.log"), token).ConfigureAwait(false);
                Assert.Contains($"session {session.SessionId}, launch 2, parent launch 1", secondLog);
                Assert.Contains($"session {session.SessionId}, launch 3, parent launch 1", thirdLog);

                File.Delete(Path.Combine(folder, ".launches", "003"));
                string crashPath = Path.Combine(folder, "simulatorverifier-004.crash.txt");
                await File.WriteAllTextAsync(crashPath, "Retained crash", token).ConfigureAwait(false);
                string resolvedRoot = RuntimeInfo.UserDataFolder;
                Environment.SetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable, Path.GetRelativePath(Environment.CurrentDirectory, resolvedRoot));
                try
                {
                    VerifierProcessResult child = await RunVerifierProcessAsync(executable, folder, arguments, token).ConfigureAwait(false);
                    Assert.AreEqual(0, child.ExitCode, child.StandardError);
                    Assert.IsTrue(File.Exists(Path.Combine(folder, "simulatorverifier-005.log")));
                }
                finally
                {
                    Environment.SetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable, resolvedRoot);
                }
                Assert.AreEqual(thirdLog, await File.ReadAllTextAsync(Path.Combine(folder, "simulatorverifier-003.log"), token).ConfigureAwait(false));
                Assert.AreEqual("Retained crash", await File.ReadAllTextAsync(crashPath, token).ConfigureAwait(false));

                await File.WriteAllTextAsync(Path.Combine(folder, ".launches", "999"), string.Empty, token).ConfigureAwait(false);
                VerifierProcessResult next = await RunVerifierProcessAsync(executable, folder, arguments, token).ConfigureAwait(false);
                Assert.AreEqual(0, next.ExitCode, next.StandardError);
                Assert.IsTrue(File.Exists(Path.Combine(folder, "simulatorverifier-1000.log")));
                Assert.AreEqual(secondLog, await File.ReadAllTextAsync(Path.Combine(folder, "simulatorverifier-002.log"), token).ConfigureAwait(false));

                session.ReportCrash(new InvalidOperationException("Test crash"));
                Assert.AreEqual(Path.ChangeExtension(session.LogPath, ".crash.txt"), session.CrashPath);
            }

            VerifierProcessResult standalone = await RunVerifierProcessAsync(executable, RuntimeInfo.UserDataFolder, arguments, token).ConfigureAwait(false);
            Assert.AreEqual(0, standalone.ExitCode, standalone.StandardError);
            string[] otherLogs = Directory.GetFiles(RuntimeInfo.SessionsFolder, "simulatorverifier-001.log", SearchOption.AllDirectories);
            Assert.HasCount(1, otherLogs);
            Assert.AreNotEqual(folder, Path.GetDirectoryName(otherLogs[0]));
        }

        [TestMethod]
        public async Task ActivityTestReportsAppendWithinSessionAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ActivityTestReportsAppendWithinSessionAsync), [], TestContext).ConfigureAwait(false))
                return;

            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            CancellationToken token = TestContext.CancellationToken;
            using (ApplicationSession session = ApplicationSession.Start())
            {
                string summaryPath = ActivityTestReports.SummaryPath(session);
                string detailsPath = ActivityTestReports.LogPath(session);
                Assert.AreEqual(Path.Combine(session.Folder, "TestingSummary.csv"), summaryPath);
                Assert.AreEqual(Path.Combine(session.Folder, "TestingLog.txt"), detailsPath);

                using (StreamWriter summary = ActivityTestReports.OpenSummaryForAppend(summaryPath))
                {
                    await summary.WriteLineAsync("Route,First,Yes,0,0,0,1.0,40.0").ConfigureAwait(false);
                }
                long previousLength = new FileInfo(summaryPath).Length;
                using (StreamWriter summary = ActivityTestReports.OpenSummaryForAppend(summaryPath))
                {
                    Assert.AreEqual(previousLength, summary.BaseStream.Position);
                    await summary.WriteLineAsync("Route,Second,No,1,0,0,2.0,30.0").ConfigureAwait(false);
                }

                string[] lines = await File.ReadAllLinesAsync(summaryPath, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(expectedArray0, lines);

                const string earlierDiagnostics = "Earlier launch diagnostics\n";
                await File.WriteAllTextAsync(detailsPath, earlierDiagnostics, token).ConfigureAwait(false);
                session.ReportCrash(new InvalidOperationException("Activity test failed"));
                string launchLog;
                using (FileStream logStream = File.Open(session.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    using (StreamReader logReader = new StreamReader(logStream))
                    {
                        launchLog = await logReader.ReadToEndAsync(token).ConfigureAwait(false);
                    }
                    string crashReport = await File.ReadAllTextAsync(session.CrashPath, token).ConfigureAwait(false);
                    ActivityTestReports.AppendLaunchDiagnostics(session);
                    Assert.AreEqual(earlierDiagnostics + launchLog + crashReport, await File.ReadAllTextAsync(detailsPath, token).ConfigureAwait(false));
                }
            }
        }

        [TestMethod]
        public async Task SavePointRefreshReusesCachedModelsAndUpdatesListMembershipAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SavePointRefreshReusesCachedModelsAndUpdatesListMembershipAsync), [], TestContext).ConfigureAwait(false))
                return;

            Assert.IsTrue(NativeTestIsolation.IsWorkerProcess);
            CancellationToken token = TestContext.CancellationToken;
            string root = RuntimeInfo.UserDataFolder;
            ContentModel content = new ContentModel();
            FolderModel folder = new FolderModel("TestFolder", root, content);
            RouteModel route = new RouteModel(WorldLocation.None) { Id = "TestRoute" };
            route.Initialize(folder);

            const string rootId = "CacheTest root";
            const string dedicatedId = "CacheTest dedicated";
            string rootSave = Path.Combine(root, rootId + FileNameExtensions.SaveFile);
            string dedicatedSave = Path.Combine(root, "Saves", dedicatedId + FileNameExtensions.SaveFile);
            _ = Directory.CreateDirectory(Path.GetDirectoryName(dedicatedSave));
            GameSaveState original = new GameSaveState
            {
                Route = route.Id,
                Path = "Test path",
                GameTime = 42,
                Simulator = new SimulatorSaveState(),
            };
            await GameSaveModelHandler.PublishNewAsync(rootSave, original, token).ConfigureAwait(false);
            await GameSaveModelHandler.PublishNewAsync(dedicatedSave, original, token).ConfigureAwait(false);

            ImmutableArray<GameSaveEntry> initial = await route.RefreshSavePoints("CacheTest", token).ConfigureAwait(false);
            Assert.HasCount(2, initial);
            GameSaveEntry rootModel = initial.Single(save => save.SourceFile() == rootSave);
            GameSaveEntry dedicatedModel = initial.Single(save => save.SourceFile() == dedicatedSave);
            Assert.IsNotNull(rootModel.Header);
            Assert.AreEqual(original.Route, rootModel.Route);
            Assert.AreEqual(original.Path, rootModel.Path);
            Assert.AreEqual(TimeSpan.FromSeconds(original.GameTime), rootModel.GameTime);
            Assert.IsNull(rootModel.ValidState);
            Assert.AreEqual(route.Hierarchy(rootId), rootModel.Hierarchy());
            Assert.AreEqual(route.Hierarchy(dedicatedId), dedicatedModel.Hierarchy());

            File.Delete(dedicatedSave);
            using (FileStream lockedSave = File.Open(rootSave, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ImmutableArray<GameSaveEntry> refreshed = await route.RefreshSavePoints("CacheTest", token).ConfigureAwait(false);
                Assert.HasCount(1, refreshed);
                Assert.AreSame(rootModel, refreshed[0]);
            }

            string movedSave = Path.Combine(root, "Saves", rootId + FileNameExtensions.SaveFile);
            File.Move(rootSave, movedSave);
            ImmutableArray<GameSaveEntry> moved = await route.RefreshSavePoints("CacheTest", token).ConfigureAwait(false);
            Assert.HasCount(1, moved);
            Assert.AreEqual(rootModel.Hierarchy(), moved[0].Hierarchy());
            Assert.AreEqual(movedSave, moved[0].SourceFile());
        }

        [TestMethod]
        public async Task ImportedSaveDiagnosticWritesSessionScopesAndExceptionAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ImportedSaveDiagnosticWritesSessionScopesAndExceptionAsync), [], TestContext).ConfigureAwait(false))
                return;

            Assert.IsTrue(NativeTestIsolation.IsWorkerProcess);
            Assert.AreEqual(Environment.GetEnvironmentVariable(RuntimeInfo.UserDataFolderEnvironmentVariable), RuntimeInfo.UserDataFolder);
            CancellationToken token = TestContext.CancellationToken;
            ContentModel content = new ContentModel();
            FolderModel folder = new FolderModel("TestFolder", RuntimeInfo.UserDataFolder, content);
            folder.Initialize(content);
            RouteModel route = new RouteModel(WorldLocation.None) { Id = "TestRoute" };
            route.Initialize(folder);

            string logPath;
            string savePath = Path.Combine(RuntimeInfo.UserDataFolder, "Incomplete" + FileNameExtensions.SaveFile);
            Assert.IsFalse(ApplicationSession.GetLogger(typeof(ContentModelConverter)).IsEnabled(LogLevel.Warning));
            using (ApplicationSession session = ApplicationSession.Start())
            {
                logPath = session.LogPath;
                session.EnableDiagnosticCounting();
                // A full model member count without its member table is an invalid native save.
                byte[] incompleteSave = [14];
                await File.WriteAllBytesAsync(savePath, incompleteSave, token).ConfigureAwait(false);
                ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                Assert.IsTrue(logger.IsEnabled(LogLevel.Warning));
                using (ContentModelConverter.BeginFolderScope(logger, folder.Id))
                using (ContentModelConverter.BeginRouteScope(logger, route.Id))
                {
                    ImmutableArray<GameSaveEntry> saves = await route.RefreshSavePoints("Incomplete", token).ConfigureAwait(false);
                    Assert.HasCount(1, saves);
                    Assert.IsNull(saves[0].Header);
                    Assert.IsFalse(saves[0].ValidState);
                    Assert.AreEqual(savePath, saves[0].SourceFile());
                    Assert.AreEqual(route.Id, saves[0].Route);
                    Assert.AreEqual("<Invalid Savepoint>", saves[0].Path);
                }
                TraceSource legacySource = new TraceSource("SessionLoggingTest", SourceLevels.Information);
                legacySource.Listeners.Clear();
                legacySource.Listeners.AddRange(Trace.Listeners);
                legacySource.TraceEvent(TraceEventType.Information, 42, "Legacy diagnostic");
                legacySource.Listeners.Clear();
                Trace.WriteLine(new InvalidOperationException("Legacy bridge exception"));

                int warnings = session.DiagnosticEventCount(TraceEventType.Warning);
                Assert.AreEqual(1, warnings);
                session.SetLogLevel(TraceEventType.Critical);
                string filteredSavePath = Path.Combine(RuntimeInfo.UserDataFolder, "Filtered" + FileNameExtensions.SaveFile);
                await File.WriteAllBytesAsync(filteredSavePath, incompleteSave, token).ConfigureAwait(false);
                _ = await route.RefreshSavePoints("Filtered", token).ConfigureAwait(false);
                Assert.AreEqual(warnings + 1, session.DiagnosticEventCount(TraceEventType.Warning));
                Trace.TraceWarning("Filtered legacy warning");
                Assert.AreEqual(warnings + 2, session.DiagnosticEventCount(TraceEventType.Warning));
            }

            Assert.IsFalse(ApplicationSession.GetLogger(typeof(ContentModelConverter)).IsEnabled(LogLevel.Warning));
            string log = await File.ReadAllTextAsync(logPath, token).ConfigureAwait(false);
            Assert.Contains($"[Information] {typeof(ApplicationSession).FullName} (LogSessionStarted): Started ", log);
            Assert.Contains($"[Warning] {typeof(GameSaveEntryHandler).FullName} (LogInvalidSave) => Import folder={folder.Id} => Import route={route.Id}: Savepoint file {savePath}", log);
            Assert.Contains("System.IO.InvalidDataException: The MemoryPack model header could not be decoded.", log);
            Assert.Contains("at FreeTrainSimulator.Models.Handler.GameSaveModelHandler.ReadHeaderAsync", log);
            Assert.Contains("[Information] LegacyTrace (42): Legacy diagnostic", log);
            Assert.Contains("[Error] LegacyTrace: Legacy bridge exception", log);
            Assert.Contains("System.InvalidOperationException: Legacy bridge exception", log);
            Assert.IsFalse(log.Contains("[Warning] LegacyTrace", StringComparison.Ordinal));
            Assert.IsFalse(log.Contains("Filtered", StringComparison.Ordinal));
        }
    }
}