using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.ImportHandler;
using FreeTrainSimulator.Models.Settings;

using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

using Tests.FreeTrainSimulator.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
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
                // A recognized signature without the rest of the header is an invalid native save.
                await File.WriteAllBytesAsync(savePath, "FTSSAVE\0"u8.ToArray(), token).ConfigureAwait(false);
                ILogger logger = ApplicationSession.GetLogger(typeof(ContentModelConverter));
                Assert.IsTrue(logger.IsEnabled(LogLevel.Warning));
                using (logger.BeginScope("Import folder={FolderId}", folder.Id))
                using (logger.BeginScope("Import route={RouteId}", route.Id))
                {
                    ImmutableArray<SavePointModel> saves = await SavePointModelHandler.ExpandSavePointModels(route, "Incomplete", token).ConfigureAwait(false);
                    Assert.HasCount(1, saves);
                    Assert.AreEqual(false, saves[0].ValidState);
                }
                int warnings = session.DiagnosticEventCount(TraceEventType.Warning);
                Assert.AreEqual(1, warnings);
                session.SetLogLevel(TraceEventType.Critical);
                string filteredSavePath = Path.Combine(RuntimeInfo.UserDataFolder, "Filtered" + FileNameExtensions.SaveFile);
                await File.WriteAllBytesAsync(filteredSavePath, "FTSSAVE\0"u8.ToArray(), token).ConfigureAwait(false);
                _ = await SavePointModelHandler.ExpandSavePointModels(route, "Filtered", token).ConfigureAwait(false);
                Assert.AreEqual(warnings + 1, session.DiagnosticEventCount(TraceEventType.Warning));
                Trace.TraceWarning("Filtered legacy warning");
                Assert.AreEqual(warnings + 2, session.DiagnosticEventCount(TraceEventType.Warning));
            }

            Assert.IsFalse(ApplicationSession.GetLogger(typeof(ContentModelConverter)).IsEnabled(LogLevel.Warning));
            string log = await File.ReadAllTextAsync(logPath, token).ConfigureAwait(false);
            StringAssert.Contains(log, $"[Warning] {typeof(SavePointModelHandler).FullName} (LogInvalidSave) => Import folder={folder.Id} => Import route={route.Id}: Savepoint file {savePath}");
            StringAssert.Contains(log, "System.IO.InvalidDataException: The native save header is missing or incomplete.");
            StringAssert.Contains(log, "at FreeTrainSimulator.Models.SaveState.GameSaveFile.ReadHeaderAsync");
            Assert.IsFalse(log.Contains("[Warning] LegacyTrace", StringComparison.Ordinal));
            Assert.IsFalse(log.Contains("Filtered", StringComparison.Ordinal));
        }
    }
}