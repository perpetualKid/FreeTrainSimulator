using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Commanding
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class GameSaveModelHandlerTests
    {
        private const int HeaderMemberCount = 10;
        private const int FullMemberCount = 14;

        public TestContext TestContext { get; set; }

        private static readonly bool[] expected = new[] { false, true, false };
        private static readonly string[] expectedArray = new[] { "checkpoint.save", "checkpoint.txt" };

        [TestMethod]
        public async Task BothPublishersWriteTheSameVersionedSaveAndHashThePublishedBytesAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-payload-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DrivingSessionMetadata session = new DrivingSessionMetadata
                {
                    SessionId = Guid.NewGuid(),
                    FolderName = "Test folder",
                    RouteId = "test-route",
                    Mode = ActivityType.Activity,
                    ScenarioId = "test-activity",
                };
                SimulatorSaveState simulator = new SimulatorSaveState { ClockTime = 42 };
                ViewerSaveState viewer = new ViewerSaveState { PlayerTrainIndex = 3 };
                ActivityEvaluationState evaluation = new ActivityEvaluationState { DistanceTravelled = 100 };
                ProfileSelectionsModel selections = new ProfileSelectionsModel { ActivityType = ActivityType.Activity };
                GameSaveState snapshot = new GameSaveState
                {
                    Route = "Test route",
                    Path = "Test path",
                    GameTime = 42,
                    DebriefEvaluation = true,
                    DrivingSession = session,
                    Simulator = simulator,
                    Viewer = viewer,
                    Evaluation = evaluation,
                    ProfileSelections = selections,
                };
                GameSaveHeader header = new GameSaveHeader
                {
                    Route = "Test route",
                    Path = "Test path",
                    GameTime = 42,
                    DebriefEvaluation = true,
                    DrivingSession = session,
                };
                string path = Path.Combine(directory.FullName, "manual" + FileNameExtensions.SaveFile);
                string boundPath = Path.Combine(directory.FullName, "bound" + FileNameExtensions.SaveFile);
                await GameSaveModelHandler.PublishNewAsync(path, snapshot, token).ConfigureAwait(false);
                byte[] digest = await GameSaveModelHandler.PublishNewWithDigestAsync(boundPath, snapshot, token).ConfigureAwait(false);

                byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                byte[] expectedHeader = MemoryPackSerializer.Serialize<GameSaveHeader>(header);
                byte[] expectedState = MemoryPackSerializer.Serialize<GameSaveState>(snapshot);
                Assert.AreSequenceEqual(expectedState, bytes);
                Assert.AreEqual(FullMemberCount, (int)bytes[0]);
                Assert.AreSequenceEqual(bytes, await File.ReadAllBytesAsync(boundPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(SHA256.HashData(bytes), digest);

                GameSaveHeader metadata = await GameSaveModelHandler.ReadHeaderAsync(path, token).ConfigureAwait(false);
                Assert.AreEqual(header, metadata);
                Assert.AreEqual(VersionInfo.Version, metadata.GameVersion);
                GameSaveState restored = await GameSaveModelHandler.ReadAsync(path, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(expectedHeader, MemoryPackSerializer.Serialize<GameSaveHeader>(restored));
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(simulator), MemoryPackSerializer.Serialize(restored.Simulator));
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(viewer), MemoryPackSerializer.Serialize(restored.Viewer));
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(evaluation), MemoryPackSerializer.Serialize(restored.Evaluation));
                Assert.AreSequenceEqual(MemoryPackSerializer.Serialize(selections), MemoryPackSerializer.Serialize(restored.ProfileSelections));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ReadHeaderStopsExactlyBeforeRestoreDataAsync()
        {
            const int restoreFileNameLength = 128 * 1024;
            GameSaveHeader expected = new GameSaveHeader { Route = new string('r', 200), Path = "Test path", GameTime = 42 };
            GameSaveState snapshot = new GameSaveState
            {
                Route = expected.Route,
                Path = expected.Path,
                GameTime = expected.GameTime,
                Simulator = new SimulatorSaveState { ClockTime = 42, WeatherFile = new string('w', restoreFileNameLength) },
            };
            byte[] bytes = MemoryPackSerializer.Serialize<GameSaveState>(snapshot);
            int tableLength = ReadMemberTableLength(bytes, FullMemberCount);
            int restoreOffset = GetRestoreDataOffset(tableLength, expected);
            Assert.IsTrue(bytes.Length - restoreOffset >= restoreFileNameLength);
            using (HeaderBoundedMemoryStream stream = new HeaderBoundedMemoryStream(bytes, restoreOffset))
            {
                GameSaveHeader actual = await HeaderModelHandler<GameSaveHeader>.ReadAsync(stream, GameSaveFilePersistence.MaxMetadataLength, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.AreEqual(expected, actual);
                Assert.AreEqual((long)restoreOffset, stream.Position);
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public async Task StandaloneSavePublishesBeforeMarkerAcknowledgementAsync(bool durable)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-marker-pending-");
            TaskCompletionSource<bool> acknowledgement = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<Task<bool>> publication = null;
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string timelinePath = Path.ChangeExtension(path, FileNameExtensions.TimelineFile);
                Guid sessionId = Guid.NewGuid();
                Guid checkpointId = Guid.NewGuid();
                GameSaveState snapshot = new GameSaveState
                {
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                };

                publication = snapshot.PublishNewWithTimelineAsync(path, sessionId, checkpointId, acknowledgement.Task, token);
                Task<bool> timeline = await publication.WaitAsync(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                await AssertReadableCheckpointAsync(path, token).ConfigureAwait(false);
                Assert.IsFalse(timeline.IsCompleted);
                Assert.IsFalse(File.Exists(timelinePath));

                acknowledgement.SetResult(durable);
                Assert.AreEqual(durable, await timeline.ConfigureAwait(false));
                Assert.AreEqual((sessionId, durable), await GameSaveStateExtensions.ReadTimelineLinkAsync(timelinePath, token).ConfigureAwait(false));
                Assert.AreEqual((sessionId, durable ? checkpointId : Guid.Empty), await GameSaveStateExtensions.ReadTimelineMarkerAsync(timelinePath, token).ConfigureAwait(false));
                if (durable)
                {
                    (_, _, GameSaveState boundSave) = await GameSaveStateExtensions.ReadMarkerCheckpointAsync(path, token).ConfigureAwait(false);
                    Assert.AreEqual(42d, boundSave.Simulator.ClockTime);
                }
            }
            finally
            {
                acknowledgement.TrySetResult(false);
                try
                {
                    if (publication != null)
                        await publication.Unwrap().ConfigureAwait(false);
                }
                finally
                {
                    directory.Delete(recursive: true);
                }
            }
        }

        [TestMethod]
        [DataRow("2.0.1-dev.619", false)]
        [DataRow(null, false)]
        [DataRow(ContentModel.MinimumVersion, true)]
        public async Task SaveCompatibilityUsesItsEmbeddedGameVersionAsync(string gameVersion, bool supported)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-version-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "versioned" + FileNameExtensions.SaveFile);
                GameSaveState snapshot = new GameSaveState
                {
                    GameVersion = gameVersion,
                    Route = "Test route",
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                };
                await File.WriteAllBytesAsync(path, MemoryPackSerializer.Serialize<GameSaveState>(snapshot), token).ConfigureAwait(false);

                GameSaveHeader header = await GameSaveModelHandler.ReadHeaderAsync(path, token).ConfigureAwait(false);
                if (supported)
                {
                    Assert.IsNotNull(header);
                    Assert.AreEqual(gameVersion, header.GameVersion);
                    await AssertReadableCheckpointAsync(path, token).ConfigureAwait(false);
                }
                else
                {
                    Assert.IsNull(header);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => GameSaveModelHandler.ReadAsync(path, token)).ConfigureAwait(false);
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("legacy prefix")]
        [DataRow("foreign model")]
        [DataRow("reserved member count")]
        [DataRow("invalid member count")]
        [DataRow("truncated table")]
        [DataRow("negative member length")]
        [DataRow("truncated metadata")]
        [DataRow("truncated payload")]
        [DataRow("trailing payload data")]
        public async Task SaveDiscoveryAndOpenEnforceTheirOwnBoundariesAsync(string corruption)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-frame-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string path = Path.Combine(directory.FullName, "test.save");
                GameSaveHeader header = new GameSaveHeader { Route = "Test route" };
                await GameSaveModelHandler.PublishNewAsync(path, new GameSaveState
                {
                    Route = header.Route,
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                }, token).ConfigureAwait(false);
                byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                int tableLength = ReadMemberTableLength(bytes, FullMemberCount);
                bool readableMetadata = false;
                switch (corruption)
                {
                    case "legacy prefix":
                        bytes = [.. "FTSSAVE\0"u8, 2, 0, 0, 0, .. bytes];
                        break;
                    case "foreign model":
                        bytes = MemoryPackSerializer.Serialize(new SimulatorSaveState { ClockTime = 42 });
                        break;
                    case "reserved member count":
                        bytes[0] = byte.MaxValue - 1;
                        break;
                    case "invalid member count":
                        bytes[0] = HeaderMemberCount;
                        break;
                    case "truncated table":
                        bytes = bytes[..(tableLength - 1)];
                        break;
                    case "negative member length":
                        bytes[1] = 0xff; // MemoryPack varint -1.
                        break;
                    case "truncated metadata":
                        bytes = bytes[..(GetRestoreDataOffset(tableLength, header) - 1)];
                        break;
                    case "truncated payload":
                        bytes = bytes[..^1];
                        readableMetadata = true;
                        break;
                    case "trailing payload data":
                        bytes = [.. bytes, 0];
                        readableMetadata = true;
                        break;
                    default:
                        Assert.Fail($"Unexpected test case: {corruption}");
                        break;
                }

                await File.WriteAllBytesAsync(path, bytes, token).ConfigureAwait(false);
                if (readableMetadata)
                    Assert.AreEqual(header, await GameSaveModelHandler.ReadHeaderAsync(path, token).ConfigureAwait(false));
                else
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => GameSaveModelHandler.ReadHeaderAsync(path, token)).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => GameSaveModelHandler.ReadAsync(path, token)).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PublishedSaveRoundTripsThroughSavePackWithoutJournalAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-timeline-save-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string savePath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string timelinePath = Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile);
                string packPath = Path.Combine(directory.FullName, "export" + FileNameExtensions.SavePackFile);
                GameSaveState snapshot = new GameSaveState
                {
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                };
                Guid sessionId = Guid.Parse("f25fe0fd-0664-4c30-8eee-e019fe5bf68d");

                await GameSaveModelHandler.PublishNewAsync(savePath, snapshot, token).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(timelinePath));
                await GameSaveModelHandler.PublishTimelineLinkAsync(savePath, sessionId, token).ConfigureAwait(false);

                byte[] link = await File.ReadAllBytesAsync(timelinePath, token).ConfigureAwait(false);
                Assert.HasCount(22, link);
                Assert.AreSequenceEqual("FTSTL1"u8.ToArray(), link[..6]);
                Assert.AreEqual(sessionId, new Guid(link.AsSpan(6)));
                Assert.HasCount(2, directory.GetFiles());

                await SavePackFile.ExportAsync(packPath, savePath, token).ConfigureAwait(false);
                string destination = directory.CreateSubdirectory("import").FullName;
                await SavePackFile.ImportAsync(packPath, destination, token).ConfigureAwait(false);
                string importedSavePath = Path.Combine(destination, "checkpoint" + FileNameExtensions.SaveFile);
                string importedLinkPath = Path.ChangeExtension(importedSavePath, FileNameExtensions.TimelineFile);
                Assert.AreSequenceEqual(link, await File.ReadAllBytesAsync(importedLinkPath, token).ConfigureAwait(false));
                await AssertReadableCheckpointAsync(importedSavePath, token).ConfigureAwait(false);
                string importedPortable = Path.ChangeExtension(importedSavePath, FileNameExtensions.JournalReplayFile);
                string importedReplay = Path.ChangeExtension(importedSavePath, FileNameExtensions.ReplayFile);
                await File.WriteAllBytesAsync(importedPortable, [1], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(importedReplay, [1], token).ConfigureAwait(false);
                File.Delete(timelinePath);
                await SavePackFile.ExportAsync(packPath, savePath, token).ConfigureAwait(false);
                using (FileStream openSave = File.Open(importedSavePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Assert.ThrowsAsync<UnauthorizedAccessException>(() => SavePackFile.ImportAsync(packPath, destination, token)).ConfigureAwait(false);
                    Assert.IsTrue(File.Exists(importedLinkPath));
                    Assert.IsTrue(File.Exists(importedPortable));
                    Assert.IsTrue(File.Exists(importedReplay));
                }
                await SavePackFile.ImportAsync(packPath, destination, token).ConfigureAwait(false);
                Assert.IsFalse(File.Exists(importedLinkPath));
                Assert.IsFalse(File.Exists(importedPortable));
                Assert.IsFalse(File.Exists(importedReplay));
                await AssertReadableCheckpointAsync(importedSavePath, token).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow("duplicate")]
        [DataRow("directory")]
        [DataRow("entry-count")]
        [DataRow("underreported-entry-count")]
        [DataRow("no-snapshot")]
        [DataRow("invalid-companion-header")]
        public async Task InvalidSavePackMetadataIsRejectedBeforeReplacingAnyFilesAsync(string caseName)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-preflight-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string destination = directory.CreateSubdirectory("import").FullName;
                string save = Path.Combine(destination, "checkpoint.save");
                string link = Path.ChangeExtension(save, FileNameExtensions.TimelineFile);
                await File.WriteAllBytesAsync(save, [1], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(link, [2], token).ConfigureAwait(false);
                string pack = Path.Combine(directory.FullName, "test.savepack");
                ZipArchive archive = await ZipFile.OpenAsync(pack, ZipArchiveMode.Create, TestContext.CancellationToken).ConfigureAwait(false);
                await using (archive.ConfigureAwait(false))
                {
                    Stream entry = await archive.CreateEntry(caseName == "no-snapshot" ? "checkpoint.txt" : "checkpoint.save").OpenAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await using (entry.ConfigureAwait(false))
                    { 
                        entry.WriteByte(3);
                    }

                    if (caseName == "duplicate")
                        archive.CreateEntry("CHECKPOINT.save");
                    else if (caseName == "directory")
                        archive.CreateEntry("folder/notes.txt");
                    else if (caseName == "invalid-companion-header")
                        archive.CreateEntry("checkpoint.timeline");
                    else if (caseName is "entry-count" or "underreported-entry-count")
                    {
                        for (int i = 0; i < 64; i++)
                            archive.CreateEntry($"notes-{i}.txt");
                    }
                }
                if (caseName is "underreported-entry-count" or "invalid-companion-header")
                {
                    byte[] zip = await File.ReadAllBytesAsync(pack, token).ConfigureAwait(false);
                    if (caseName == "underreported-entry-count")
                    {
                        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(zip.Length - 14, 2), 1);
                        BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(zip.Length - 12, 2), 1);
                    }
                    else
                    {
                        int central = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(zip.Length - 6, 4));
                        int companion = central + 46 + "checkpoint.save".Length;
                        int local = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(companion + 42, 4));
                        zip[local] = 0;
                    }
                    await File.WriteAllBytesAsync(pack, zip, token).ConfigureAwait(false);
                }

                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SavePackFile.ImportAsync(pack, destination, token)).ConfigureAwait(false);
                Assert.AreSequenceEqual(new byte[] { 1 }, await File.ReadAllBytesAsync(save, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(new byte[] { 2 }, await File.ReadAllBytesAsync(link, token).ConfigureAwait(false));
                Assert.HasCount(2, Directory.GetFiles(destination));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        [DataRow(2u)]
        [DataRow(3u)]
        [DataRow(4u)]
        [DataRow(2147483649u)]
        public async Task SavePackWithInvalidDeclaredLengthPreservesTheExistingSaveAsync(uint declaredLength)
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-length-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string destination = directory.CreateSubdirectory("import").FullName;
                string save = Path.Combine(destination, "checkpoint.save");
                await File.WriteAllBytesAsync(save, [42], token).ConfigureAwait(false);
                string pack = Path.Combine(directory.FullName, "test.savepack");
                ZipArchive archive = await ZipFile.OpenAsync(pack, ZipArchiveMode.Create, TestContext.CancellationToken).ConfigureAwait(false);
                await using (archive.ConfigureAwait(false))
                {
                    Stream entry = await archive.CreateEntry("checkpoint.save").OpenAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await using (entry.ConfigureAwait(false))
                    {
                        await entry.WriteAsync(new byte[] { 1, 2, 3 }, token).ConfigureAwait(false);
                    }
                }

                byte[] zip = await File.ReadAllBytesAsync(pack, token).ConfigureAwait(false);
                // This one-file ZIP has no comment or ZIP64 data. Change the directory's declared expanded length only.
                int directoryOffset = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(zip.Length - 6, 4));
                BinaryPrimitives.WriteUInt32LittleEndian(zip.AsSpan(directoryOffset + 24, 4), declaredLength);
                if (declaredLength == 3)
                    zip[directoryOffset + 16] ^= 1;
                await File.WriteAllBytesAsync(pack, zip, token).ConfigureAwait(false);

                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SavePackFile.ImportAsync(pack, destination, token)).ConfigureAwait(false);
                Assert.AreSequenceEqual("*"u8.ToArray(), await File.ReadAllBytesAsync(save, token).ConfigureAwait(false));
                Assert.HasCount(1, Directory.GetFiles(destination));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ImportsSmallSavePackWithZip64DirectoryAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-zip64-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string pack = Path.Combine(directory.FullName, "zip64.savepack");
                ZipArchive archive = await ZipFile.OpenAsync(pack, ZipArchiveMode.Create, token).ConfigureAwait(false);
                await using (archive.ConfigureAwait(false))
                {
                    Stream entry = await archive.CreateEntry("checkpoint.save").OpenAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await using (entry.ConfigureAwait(false))
                    {
                        await entry.WriteAsync(new byte[] { 1, 2, 3 }, token).ConfigureAwait(false);
                    }
                }

                byte[] zip = await File.ReadAllBytesAsync(pack, token).ConfigureAwait(false);
                int footer = zip.Length - 22;
                byte[] zip64Footer = new byte[76];
                "PK\u0006\u0006"u8.CopyTo(zip64Footer);
                BinaryPrimitives.WriteInt64LittleEndian(zip64Footer.AsSpan(4), 44);
                BinaryPrimitives.WriteUInt16LittleEndian(zip64Footer.AsSpan(12), 45);
                BinaryPrimitives.WriteUInt16LittleEndian(zip64Footer.AsSpan(14), 45);
                BinaryPrimitives.WriteInt64LittleEndian(zip64Footer.AsSpan(24), 1);
                BinaryPrimitives.WriteInt64LittleEndian(zip64Footer.AsSpan(32), 1);
                BinaryPrimitives.WriteInt64LittleEndian(zip64Footer.AsSpan(40), BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(footer + 12)));
                BinaryPrimitives.WriteInt64LittleEndian(zip64Footer.AsSpan(48), BinaryPrimitives.ReadUInt32LittleEndian(zip.AsSpan(footer + 16)));
                "PK\u0006\u0007"u8.CopyTo(zip64Footer.AsSpan(56));
                BinaryPrimitives.WriteInt64LittleEndian(zip64Footer.AsSpan(64), footer);
                BinaryPrimitives.WriteUInt32LittleEndian(zip64Footer.AsSpan(72), 1);
                zip.AsSpan(footer + 8, 12).Fill(byte.MaxValue);
                await File.WriteAllBytesAsync(pack, [.. zip.AsSpan(0, footer), .. zip64Footer, .. zip.AsSpan(footer)], token).ConfigureAwait(false);

                string destination = directory.CreateSubdirectory("import").FullName;
                await SavePackFile.ImportAsync(pack, destination, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(Path.Combine(destination, "checkpoint.save"), token).ConfigureAwait(false));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PackTransferOnlyIncludesSnapshotsAndTheirRecognizedCompanionsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-companions-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string save = Path.Combine(directory.FullName, "checkpoint.save");
                string pack = Path.Combine(directory.FullName, "test.savepack");
                await File.WriteAllBytesAsync(save, [1], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.ChangeExtension(save, ".txt"), [2], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.ChangeExtension(save, ".config"), [3], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.Combine(directory.FullName, "checkpoint.other.txt"), [4], token).ConfigureAwait(false);
                await SavePackFile.ExportAsync(pack, save, token).ConfigureAwait(false);
                ZipArchive archive = await ZipFile.OpenAsync(pack, ZipArchiveMode.Update, token).ConfigureAwait(false);
                    await using (archive.ConfigureAwait(false))
                {
                    Assert.AreSequenceEqual(expectedArray, archive.Entries.Select(entry => entry.FullName));
                    archive.CreateEntry("checkpoint.config");
                    archive.CreateEntry("unrelated.txt");
                    archive.CreateEntry("orphan.replay");
                    for (int i = 0; i < 59; i++)
                        archive.CreateEntry($"unrelated-{i}.txt");
                }

                string destination = directory.CreateSubdirectory("import").FullName;
                await SavePackFile.ImportAsync(pack, destination, token).ConfigureAwait(false);
                Assert.AreSequenceEqual(expectedArray, Directory.GetFiles(destination).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task PreCanceledSavePackTransfersLeaveExistingFilesUntouchedAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-pack-cancel-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                CancellationToken canceled = new CancellationToken(true);
                string savePath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string packPath = Path.ChangeExtension(savePath, FileNameExtensions.SavePackFile);
                await File.WriteAllBytesAsync(savePath, new byte[] { 1 }, token).ConfigureAwait(false);
                await SavePackFile.ExportAsync(packPath, savePath, token).ConfigureAwait(false);
                byte[] originalPack = await File.ReadAllBytesAsync(packPath, token).ConfigureAwait(false);

                await File.WriteAllBytesAsync(savePath, new byte[] { 2 }, token).ConfigureAwait(false);
                await Assert.ThrowsAsync<OperationCanceledException>(() => SavePackFile.ExportAsync(packPath, savePath, canceled)).ConfigureAwait(false);
                await Assert.ThrowsAsync<OperationCanceledException>(() => SavePackFile.ImportAsync(packPath, directory.FullName, canceled)).ConfigureAwait(false);

                Assert.AreSequenceEqual(originalPack, await File.ReadAllBytesAsync(packPath, token).ConfigureAwait(false));
                Assert.AreSequenceEqual(new byte[] { 2 }, await File.ReadAllBytesAsync(savePath, token).ConfigureAwait(false));
                Assert.HasCount(2, directory.GetFiles());
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task FailedPublicationsPreserveExistingCheckpointAndLeaveNoStagingFilesAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-timeline-failure-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string savePath = Path.Combine(directory.FullName, "checkpoint" + FileNameExtensions.SaveFile);
                string canceledPath = Path.Combine(directory.FullName, "canceled" + FileNameExtensions.SaveFile);
                GameSaveState snapshot = new GameSaveState
                {
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                };
                await GameSaveModelHandler.PublishNewAsync(savePath, snapshot, token).ConfigureAwait(false);

                GameSaveState replacement = new GameSaveState
                {
                    Simulator = new SimulatorSaveState { ClockTime = 99 },
                };
                await Assert.ThrowsAsync<IOException>(() => GameSaveModelHandler.PublishNewAsync(savePath, replacement, token)).ConfigureAwait(false);
                await Assert.ThrowsAsync<OperationCanceledException>(() => GameSaveModelHandler.PublishNewAsync(canceledPath, snapshot, new CancellationToken(true))).ConfigureAwait(false);
                Assert.HasCount(1, directory.GetFiles());
                await AssertReadableCheckpointAsync(savePath, token).ConfigureAwait(false);

                Guid sessionId = Guid.NewGuid();
                await GameSaveModelHandler.PublishTimelineLinkAsync(savePath, sessionId, token).ConfigureAwait(false);
                await Assert.ThrowsAsync<IOException>(() => GameSaveModelHandler.PublishTimelineLinkAsync(savePath, Guid.NewGuid(), token)).ConfigureAwait(false);
                byte[] link = await File.ReadAllBytesAsync(Path.ChangeExtension(savePath, FileNameExtensions.TimelineFile), token).ConfigureAwait(false);
                Assert.AreEqual(sessionId, new Guid(link.AsSpan(6)));
                Assert.HasCount(2, directory.GetFiles());
                await AssertReadableCheckpointAsync(savePath, token).ConfigureAwait(false);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task DiscoversLocalExactReplayProfilesWithoutOpeningSaveOrJournalAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-local-replay-catalog-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DirectoryInfo recovery = directory.CreateSubdirectory("Sessions");
                Guid sessionId = Guid.NewGuid();
                DirectoryInfo origin = recovery.CreateSubdirectory(sessionId.ToString("N"));
                ProfileSelectionsModel selections = new ProfileSelectionsModel { ActivityType = ActivityType.Explorer, FolderName = "Test content" };
                byte[] metadata = RecoveryBaselineHeaderCodec.Encode(sessionId, selections, "Recording profile", "Route", "Path", "Consist");
                await File.WriteAllBytesAsync(Path.Combine(origin.FullName, "0001.baseline"), metadata, token).ConfigureAwait(false);
                string journal = Path.Combine(origin.FullName, "0001.journal");
                string exact = Path.Combine(directory.FullName, "exact" + FileNameExtensions.SaveFile);
                string associationOnly = Path.Combine(directory.FullName, "association" + FileNameExtensions.SaveFile);
                string unavailable = Path.Combine(directory.FullName, "unavailable" + FileNameExtensions.SaveFile);
                string corrupt = Path.Combine(directory.FullName, "corrupt" + FileNameExtensions.SaveFile);
                Guid checkpointId = Guid.NewGuid();
                await File.WriteAllBytesAsync(journal, [0], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(exact, [0], token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishMarkerTimelineLinkAsync(exact, sessionId, checkpointId, new byte[32], token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishTimelineLinkAsync(associationOnly, sessionId, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishMarkerTimelineLinkAsync(unavailable, Guid.NewGuid(), Guid.NewGuid(), new byte[32], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.ChangeExtension(corrupt, FileNameExtensions.TimelineFile), [0], token).ConfigureAwait(false);

                using (FileStream lockedSave = File.Open(exact, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    using (FileStream lockedJournal = File.Open(journal, FileMode.Open, FileAccess.Read, FileShare.None))
                    {
                        ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)> result = await SaveTimelineCatalog.DiscoverLocalReplayCheckpointsAsync(
                            [associationOnly, corrupt, unavailable, exact], recovery.FullName, token).ConfigureAwait(false);
                        Assert.HasCount(1, result);
                        Assert.AreEqual((sessionId, checkpointId, "Recording profile"), result[exact]);
                    }
                }
                File.Delete(journal);
                Assert.IsEmpty(await SaveTimelineCatalog.DiscoverLocalReplayCheckpointsAsync([exact], recovery.FullName, token).ConfigureAwait(false));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task ResolvesLatestAndExplicitSavesWithoutMixingManualReplayCheckpointsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-launch-layout-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                Assert.ThrowsExactly<FileNotFoundException>(() => SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: false));
                DirectoryInfo dedicated = directory.CreateSubdirectory("Saves");
                DirectoryInfo external = directory.CreateSubdirectory("External");
                string rootSave = Path.Combine(directory.FullName, "checkpoint.save");
                string dedicatedSave = Path.Combine(dedicated.FullName, "checkpoint.save");
                string externalSave = Path.Combine(external.FullName, "checkpoint.save");
                await File.WriteAllBytesAsync(rootSave, [1], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(dedicatedSave, [2], token).ConfigureAwait(false);
                await File.WriteAllBytesAsync(externalSave, [3], token).ConfigureAwait(false);
                File.SetLastWriteTimeUtc(rootSave, DateTime.UnixEpoch.AddMinutes(1));
                File.SetLastWriteTimeUtc(dedicatedSave, DateTime.UnixEpoch.AddMinutes(2));

                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: false));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: true));
                File.SetLastWriteTimeUtc(dedicatedSave, File.GetLastWriteTimeUtc(rootSave));
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, null, includeDedicatedFolder: true));
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, "checkpoint", includeDedicatedFolder: true));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, Path.Combine("Saves", "checkpoint"), includeDedicatedFolder: false));
                Assert.AreEqual(externalSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, externalSave, includeDedicatedFolder: false));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(dedicated.FullName, "target.save"), "checkpoint", directory.FullName));
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(directory.FullName, "target.save"), "checkpoint", directory.FullName));
                Assert.AreEqual(externalSave, SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(external.FullName, "target.save"), "checkpoint", directory.FullName));

                Guid sessionId = Guid.NewGuid();
                await GameSaveModelHandler.PublishTimelineLinkAsync(rootSave, sessionId, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishTimelineLinkAsync(dedicatedSave, sessionId, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishTimelineLinkAsync(externalSave, sessionId, token).ConfigureAwait(false);
                string[] expectedManagedLinks = [Path.ChangeExtension(rootSave, FileNameExtensions.TimelineFile), Path.ChangeExtension(dedicatedSave, FileNameExtensions.TimelineFile)];
                Assert.AreSequenceEqual(expectedManagedLinks, SaveFileResolver.EnumeratePreviousSaveLinks(rootSave, directory.FullName));
                Assert.AreSequenceEqual(expectedManagedLinks.Reverse(), SaveFileResolver.EnumeratePreviousSaveLinks(dedicatedSave, directory.FullName));
                Assert.AreSequenceEqual(new[] { Path.ChangeExtension(externalSave, FileNameExtensions.TimelineFile) }, SaveFileResolver.EnumeratePreviousSaveLinks(externalSave, directory.FullName));

                File.Delete(rootSave);
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, "checkpoint.save", includeDedicatedFolder: false));
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, "checkpoint.save", includeDedicatedFolder: true));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task DiscoversSaveLayoutsWithoutMixingSameStemCompanionsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mixed-save-layout-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DirectoryInfo dedicated = directory.CreateSubdirectory("Saves");
                DirectoryInfo nested = dedicated.CreateSubdirectory("Nested");
                Guid drivingSessionId = Guid.NewGuid();
                string sessionSaveFolder = SaveFileResolver.GetSessionSaveFolder(directory.FullName, drivingSessionId);
                Assert.AreEqual(Path.Combine(dedicated.FullName, drivingSessionId.ToString("N")), sessionSaveFolder);
                Directory.CreateDirectory(sessionSaveFolder);
                string leaf = "route.v2 checkpoint" + FileNameExtensions.SaveFile;
                string rootSave = Path.Combine(directory.FullName, leaf);
                string dedicatedSave = Path.Combine(dedicated.FullName, leaf);
                string nestedSave = Path.Combine(nested.FullName, leaf);
                string sessionSave = Path.Combine(sessionSaveFolder, "route.v2 session checkpoint" + FileNameExtensions.SaveFile);
                GameSaveState snapshot = new GameSaveState
                {
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                };
                await GameSaveModelHandler.PublishNewAsync(rootSave, snapshot, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishNewAsync(dedicatedSave, snapshot, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishNewAsync(nestedSave, snapshot, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishNewAsync(sessionSave, snapshot, token).ConfigureAwait(false);
                Guid sessionId = Guid.NewGuid();
                DirectoryInfo recovery = directory.CreateSubdirectory("Sessions");
                DirectoryInfo session = recovery.CreateSubdirectory(sessionId.ToString("N"));
                byte[] baseline = [.. RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), .. new byte[33]];
                await File.WriteAllBytesAsync(Path.Combine(session.FullName, "0001.baseline"), baseline, token).ConfigureAwait(false);
                string journal = Path.Combine(session.FullName, "0001.journal");
                await File.WriteAllBytesAsync(journal, [1], token).ConfigureAwait(false);
                ImmutableArray<RecoveryCandidate> candidates = RecoveryCatalog.DiscoverCandidates(recovery.FullName);
                Assert.HasCount(1, candidates);
                await GameSaveModelHandler.PublishTimelineLinkAsync(dedicatedSave, sessionId, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishTimelineLinkAsync(nestedSave, sessionId, token).ConfigureAwait(false);
                await GameSaveModelHandler.PublishTimelineLinkAsync(sessionSave, sessionId, token).ConfigureAwait(false);

                Assert.AreSequenceEqual(new[] { rootSave }, SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route.v2", includeDedicatedFolder: false));
                Assert.AreSequenceEqual(new[] { rootSave, dedicatedSave, sessionSave }, SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route.v2", includeDedicatedFolder: true));
                Assert.AreEqual(sessionSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, Path.GetFileName(sessionSave), includeDedicatedFolder: true));
                Assert.AreEqual(sessionSave, SaveFileResolver.ResolveManualReplayCheckpoint(sessionSave, Path.GetFileNameWithoutExtension(sessionSave), directory.FullName));
                Assert.IsNull(SaveFileResolver.ResolveManualReplayCheckpoint(sessionSave, Path.GetFileNameWithoutExtension(rootSave), directory.FullName));
                Assert.AreSequenceEqual(new[] { Path.ChangeExtension(sessionSave, FileNameExtensions.TimelineFile), Path.ChangeExtension(dedicatedSave, FileNameExtensions.TimelineFile) },
                    SaveFileResolver.EnumeratePreviousSaveLinks(sessionSave, directory.FullName));
                await AssertReadableCheckpointAsync(sessionSave, token).ConfigureAwait(false);
                Assert.IsEmpty(SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route.v3", includeDedicatedFolder: true));
                Assert.IsEmpty(await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, token).ConfigureAwait(false));
                using (FileStream lockedSave = File.Open(dedicatedSave, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    ILookup<Guid, SaveTimelineCheckpoint> result = await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, includeDedicatedFolder: true, token).ConfigureAwait(false);
                    CollectionAssert.AreEquivalent(new[] { dedicatedSave, sessionSave }, result[sessionId].Select(checkpoint => checkpoint.SavePath).ToArray());
                }

                using (FileStream activeJournal = File.Open(journal, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    ImmutableArray<RecoveryCandidate> inactiveSessions = RecoveryCatalog.DiscoverCandidates(recovery.FullName);
                    Assert.IsEmpty(inactiveSessions);
                    Assert.IsEmpty(await SaveTimelineCatalog.DiscoverAsync(directory.FullName, inactiveSessions, includeDedicatedFolder: true, token).ConfigureAwait(false));
                }

                // A link without its own snapshot must not attach to the same stem in the other layout.
                File.Delete(dedicatedSave);
                Assert.AreSequenceEqual(new[] { sessionSave }, (await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, includeDedicatedFolder: true, token).ConfigureAwait(false))[sessionId]
                    .Select(checkpoint => checkpoint.SavePath));
                string legacyStem = Path.GetFileNameWithoutExtension(rootSave);
                Assert.AreEqual(rootSave, SaveFileResolver.ResolveManualReplayCheckpoint(sessionSave, legacyStem, directory.FullName));
                File.Delete(Path.ChangeExtension(dedicatedSave, FileNameExtensions.TimelineFile));
                await GameSaveModelHandler.PublishNewAsync(dedicatedSave, snapshot, token).ConfigureAwait(false);
                await AssertReadableCheckpointAsync(rootSave, token).ConfigureAwait(false);
                await AssertReadableCheckpointAsync(dedicatedSave, token).ConfigureAwait(false);
                File.Delete(rootSave);
                Assert.AreEqual(dedicatedSave, SaveFileResolver.ResolveManualReplayCheckpoint(sessionSave, legacyStem, directory.FullName));
                File.Delete(nestedSave);
                Assert.IsNull(SaveFileResolver.ResolveManualReplayCheckpoint(nestedSave, legacyStem, directory.FullName));

                string otherSessionFolder = Directory.CreateDirectory(SaveFileResolver.GetSessionSaveFolder(directory.FullName, Guid.NewGuid())).FullName;
                Assert.IsNull(SaveFileResolver.ResolveManualReplayCheckpoint(Path.Combine(otherSessionFolder, "target.save"), Path.GetFileNameWithoutExtension(sessionSave), directory.FullName));
                string duplicateSave = Path.Combine(otherSessionFolder, Path.GetFileName(sessionSave));
                File.Copy(sessionSave, duplicateSave);
                Assert.ThrowsExactly<InvalidDataException>(() => SaveFileResolver.ResolveLaunchSave(directory.FullName, Path.GetFileName(sessionSave), includeDedicatedFolder: true));
                Assert.AreEqual(sessionSave, SaveFileResolver.ResolveLaunchSave(directory.FullName, sessionSave, includeDedicatedFolder: true));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task DiscoversPinnedCandidatesWithoutOpeningSavePayloadsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-timeline-catalog-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                DirectoryInfo recovery = directory.CreateSubdirectory("Sessions");
                Guid sessionId = Guid.NewGuid();
                Guid missingSessionId = Guid.NewGuid();
                DirectoryInfo session = recovery.CreateSubdirectory(sessionId.ToString("N"));
                // Discovery checks framing only; the fixture is not used to restore a journal.
                byte[] baseline = [.. RecoveryBaselineHeaderCodec.EncodeWithoutSummary(), .. new byte[33]];
                await File.WriteAllBytesAsync(Path.Combine(session.FullName, "0001.baseline"), baseline, token).ConfigureAwait(false);
                string journalPath = Path.Combine(session.FullName, "0001.journal");
                await File.WriteAllBytesAsync(journalPath, [1], token).ConfigureAwait(false);
                ImmutableArray<RecoveryCandidate> candidates = RecoveryCatalog.DiscoverCandidates(recovery.FullName);
                Assert.HasCount(1, candidates);

                string older = await PublishCheckpointAsync("older", sessionId, 1, ActivityType.Explorer).ConfigureAwait(false);
                string newer = await PublishCheckpointAsync("newer", sessionId, 2, ActivityType.Explorer).ConfigureAwait(false);
                File.Delete(Path.ChangeExtension(newer, FileNameExtensions.TimelineFile));
                // Discovery checks the sidecar shape, not the digest or whether the marker exists in the journal.
                await GameSaveModelHandler.PublishMarkerTimelineLinkAsync(newer, sessionId, Guid.NewGuid(), new byte[32], token).ConfigureAwait(false);
                await PublishCheckpointAsync("unmatched-run", missingSessionId, 4, ActivityType.Explorer).ConfigureAwait(false);
                string corruptLink = await PublishCheckpointAsync("corrupt-link", sessionId, 5, ActivityType.Explorer).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.ChangeExtension(corruptLink, FileNameExtensions.TimelineFile), new byte[22], token).ConfigureAwait(false);
                string missingSnapshot = await PublishCheckpointAsync("missing-snapshot", sessionId, 6, ActivityType.Explorer).ConfigureAwait(false);
                File.Delete(missingSnapshot);
                string corruptSnapshot = await PublishCheckpointAsync("corrupt-snapshot", sessionId, 7, ActivityType.Explorer).ConfigureAwait(false);
                await File.WriteAllBytesAsync(corruptSnapshot, [0], token).ConfigureAwait(false);
                File.SetLastWriteTimeUtc(corruptSnapshot, DateTime.UnixEpoch.AddSeconds(7));
                string emptySnapshot = await PublishCheckpointAsync("empty-snapshot", sessionId, 8, ActivityType.Explorer).ConfigureAwait(false);
                await File.WriteAllBytesAsync(emptySnapshot, [], token).ConfigureAwait(false);

                ILookup<Guid, SaveTimelineCheckpoint> result;
                using (FileStream lockedSave = File.Open(newer, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    result = await SaveTimelineCatalog.DiscoverAsync(directory.FullName, candidates, token).ConfigureAwait(false);
                    Assert.AreSequenceEqual(new[] { corruptSnapshot, newer, older }, result[sessionId].Select(checkpoint => checkpoint.SavePath));
                    Assert.AreSequenceEqual(expected, result[sessionId].Select(checkpoint => checkpoint.HasMarkerLink));
                    Assert.IsEmpty(result[missingSessionId]);
                }
                File.Delete(journalPath);
                result = await SaveTimelineCatalog.DiscoverAsync(directory.FullName, RecoveryCatalog.DiscoverCandidates(recovery.FullName), token).ConfigureAwait(false);
                Assert.IsEmpty(result);
                await AssertReadableCheckpointAsync(newer, token).ConfigureAwait(false);

                async Task<string> PublishCheckpointAsync(string name, Guid id, int order, ActivityType mode)
                {
                    string path = Path.Combine(directory.FullName, name + FileNameExtensions.SaveFile);
                    GameSaveState snapshot = new GameSaveState
                    {
                        RealSaveTime = DateTime.UnixEpoch.AddSeconds(order),
                        Simulator = new SimulatorSaveState { ClockTime = 42 },
                        Viewer = new ViewerSaveState(),
                        ProfileSelections = new ProfileSelectionsModel { ActivityType = mode },
                    };
                    await GameSaveModelHandler.PublishNewAsync(path, snapshot, token).ConfigureAwait(false);
                    File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(order));
                    await GameSaveModelHandler.PublishTimelineLinkAsync(path, id, token).ConfigureAwait(false);
                    return path;
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task BrowsesDrivingSessionHeadersWithoutValidPayloadsAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-save-browse-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string first = Path.Combine(directory.FullName, "first" + FileNameExtensions.SaveFile);
                string second = Path.Combine(directory.CreateSubdirectory("Saves").FullName, "second" + FileNameExtensions.SaveFile);
                string legacy = Path.Combine(directory.FullName, "legacy" + FileNameExtensions.SaveFile);
                DrivingSessionMetadata session = new DrivingSessionMetadata
                {
                    SessionId = Guid.NewGuid(), FolderName = "First installation", RouteId = "same-route",
                    Mode = ActivityType.Activity, ScenarioId = "same-activity",
                };
                DrivingSessionMetadata other = session with { SessionId = Guid.NewGuid(), FolderName = "Second installation" };
                await WriteHeaderWithBrokenPayloadAsync(first, session).ConfigureAwait(false);
                await WriteHeaderWithBrokenPayloadAsync(second, other).ConfigureAwait(false);
                await WriteHeaderWithBrokenPayloadAsync(legacy, null).ConfigureAwait(false);

                ImmutableDictionary<string, GameSaveHeader> headers = await SaveBrowseCatalog.DiscoverAsync(directory.FullName, token).ConfigureAwait(false);
                Assert.HasCount(3, headers);
                Assert.AreEqual(session, headers[first].DrivingSession);
                Assert.AreEqual(other, headers[second].DrivingSession);
                Assert.AreEqual("same-route", headers[legacy].Route);
                Assert.IsNull(headers[legacy].DrivingSession);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => GameSaveModelHandler.ReadAsync(first, token)).ConfigureAwait(false);

                async Task WriteHeaderWithBrokenPayloadAsync(string path, DrivingSessionMetadata metadata)
                {
                    GameSaveHeader header = new GameSaveHeader { Route = "same-route", DrivingSession = metadata };
                    await GameSaveModelHandler.PublishNewAsync(path, new GameSaveState
                    {
                        Route = header.Route,
                        DrivingSession = header.DrivingSession,
                        Simulator = new SimulatorSaveState { ClockTime = 42 },
                    }, token).ConfigureAwait(false);
                    byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                    int tableLength = ReadMemberTableLength(bytes, FullMemberCount);
                    using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
                    {
                        // Keep the table and bounded header, but replace the payload with a single invalid byte.
                        stream.Position = GetRestoreDataOffset(tableLength, header);
                        stream.WriteByte(255);
                        stream.SetLength(stream.Position);
                    }
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task MapsOnlyTheImportedCopyToTheSelectedFolderAsync()
        {
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mapped-pack-");
            try
            {
                CancellationToken token = TestContext.CancellationToken;
                string original = Path.Combine(directory.FullName, "renamed checkpoint" + FileNameExtensions.SaveFile);
                string pack = Path.Combine(directory.FullName, "shared" + FileNameExtensions.SavePackFile);
                DrivingSessionMetadata session = new DrivingSessionMetadata { SessionId = Guid.NewGuid(), FolderName = "Folder A", RouteId = "route", Mode = ActivityType.Explorer };
                await GameSaveModelHandler.PublishNewAsync(original, new GameSaveState
                {
                    Route = "route",
                    DrivingSession = session,
                    Simulator = new SimulatorSaveState { ClockTime = 42 },
                }, token).ConfigureAwait(false);
                Guid run = Guid.NewGuid();
                await GameSaveModelHandler.PublishTimelineLinkAsync(original, run, token).ConfigureAwait(false);
                await SavePackFile.ExportAsync(pack, original, token).ConfigureAwait(false);

                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SavePackFile.ImportAsync(pack, directory.FullName, "Folder B", "different-route", token)).ConfigureAwait(false);
                await SavePackFile.ImportAsync(pack, directory.FullName, "Folder B", "route", token).ConfigureAwait(false);

                ImmutableDictionary<string, GameSaveHeader> headers = await SaveBrowseCatalog.DiscoverAsync(directory.FullName, token).ConfigureAwait(false);
                Assert.HasCount(2, headers);
                string copy = headers.Keys.Single(path => path != original);
                Assert.IsEmpty(SaveFileResolver.EnumerateSaveFiles(directory.FullName, "route", includeDedicatedFolder: true));
                Assert.AreSequenceEqual(new[] { copy }, SaveFileResolver.EnumerateMappedSaveFiles(directory.FullName));
                Assert.IsNull(headers[original].ImportedFolderName);
                Assert.AreEqual("Folder B", headers[copy].ImportedFolderName);
                Assert.AreEqual(session, headers[copy].DrivingSession);
                Assert.AreSequenceEqual(await File.ReadAllBytesAsync(original, token).ConfigureAwait(false), await File.ReadAllBytesAsync(copy, token).ConfigureAwait(false));
                Assert.AreEqual((run, false), await GameSaveModelHandler.ReadTimelineLinkAsync(Path.ChangeExtension(copy, FileNameExtensions.TimelineFile), token).ConfigureAwait(false));

                DeletedSaveStore trash = new DeletedSaveStore(directory.FullName, Path.Combine(directory.FullName, "Save Trash"));
                trash.Delete(copy);
                Assert.IsNull(await ImportedSaveFolder.ReadAsync(copy, "route", token).ConfigureAwait(false));
                trash.Restore(trash.EnumerateDeletedSaves().Single());
                Assert.AreEqual("Folder B", await ImportedSaveFolder.ReadAsync(copy, "route", token).ConfigureAwait(false));

                await SavePackFile.ExportAsync(pack, copy, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SavePackFile.ImportAsync(pack, directory.FullName, token)).ConfigureAwait(false);
                Assert.AreEqual("Folder B", await ImportedSaveFolder.ReadAsync(copy, "route", token).ConfigureAwait(false));
                string otherUser = directory.CreateSubdirectory("other-user").FullName;
                await SavePackFile.ImportAsync(pack, otherUser, token).ConfigureAwait(false);
                Assert.IsNull(await ImportedSaveFolder.ReadAsync(Path.Combine(otherUser, Path.GetFileName(copy)), "route", token).ConfigureAwait(false));

                string multiplayer = Path.Combine(directory.FullName, "multiplayer" + FileNameExtensions.SaveFile);
                await GameSaveModelHandler.PublishNewAsync(multiplayer, new GameSaveState
                {
                    Route = "route",
                    MultiplayerGame = true,
                    Simulator = new SimulatorSaveState(),
                }, token).ConfigureAwait(false);
                await SavePackFile.ExportAsync(pack, multiplayer, token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SavePackFile.ImportAsync(pack, otherUser, "Folder B", "route", token)).ConfigureAwait(false);
                Assert.IsEmpty(SaveFileResolver.EnumerateMappedSaveFiles(otherUser));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static async Task AssertReadableCheckpointAsync(string path, CancellationToken token)
        {
            GameSaveState restored = await GameSaveModelHandler.ReadAsync(path, token).ConfigureAwait(false);
            Assert.AreEqual(42d, restored.Simulator.ClockTime);
        }

        private static int GetRestoreDataOffset(int tableLength, GameSaveHeader header)
        {
            byte[] headerBytes = MemoryPackSerializer.Serialize<GameSaveHeader>(header);
            int headerDataLength = headerBytes.Length - ReadMemberTableLength(headerBytes, HeaderMemberCount);
            return tableLength + headerDataLength;
        }

        private static int ReadMemberTableLength(ReadOnlySpan<byte> modelBytes, int expectedMemberCount)
        {
            MemoryPackReader reader = new MemoryPackReader(modelBytes, null);
            try
            {
                Assert.IsTrue(reader.TryReadObjectHeader(out byte memberCount));
                Assert.AreEqual(expectedMemberCount, (int)memberCount);
                for (int i = 0; i < memberCount; i++)
                    _ = reader.ReadVarIntInt32();
                return reader.Consumed;
            }
            finally
            {
                reader.Dispose();
            }
        }

        private sealed class HeaderBoundedMemoryStream(byte[] bytes, int readLimit) : MemoryStream(bytes, writable: false)
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                AssertWithinHeader(count);
                return base.Read(buffer, offset, count);
            }

            public override int Read(Span<byte> buffer)
            {
                AssertWithinHeader(buffer.Length);
                return base.Read(buffer);
            }

            public override int ReadByte()
            {
                AssertWithinHeader(1);
                return base.ReadByte();
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                AssertWithinHeader(count);
                return base.ReadAsync(buffer, offset, count, cancellationToken);
            }

            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
            {
                AssertWithinHeader(buffer.Length);
                return base.ReadAsync(buffer, cancellationToken);
            }

            private void AssertWithinHeader(int count) =>
                Assert.IsTrue(count <= readLimit - Position, $"Read of {count} bytes at {Position} crosses the restore boundary at {readLimit}.");
        }
    }
}