using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Handler;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RouteClockShiftsReplayAtOrderedMarkersAndElapsedCutoffsAsync(bool exploreActivity)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(RouteClockShiftsReplayAtOrderedMarkersAndElapsedCutoffsAsync), [exploreActivity], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-clock-shift-");
            Guid session = Guid.NewGuid();
            string recoveryRoot = directory.CreateSubdirectory("Sessions").FullName;
            string folder = Directory.CreateDirectory(Path.Combine(recoveryRoot, session.ToString("N"))).FullName;
            (string JournalPath, string BaselinePath) root = RetainedPair(folder, "0001");
            (string JournalPath, string BaselinePath) successor = RetainedPair(folder, "0002");
            CommandJournalRecording recording = null;
            try
            {
                const string profile = "Clock Shift Explore";
                Simulation live = await CreateExploreAsync(false, false, false, Path.Combine(directory.FullName, "Content"), TractionSwitchDevice.None,
                    false, false, 3, profile, string.Empty, string.Empty, exploreActivity).ConfigureAwait(false);
                string dataRoot = Path.GetDirectoryName(ModelFileResolver<ContentModel>.FolderPath(null));
                if (!exploreActivity)
                    await PersistVerifierProfileAsync(live, dataRoot, token).ConfigureAwait(false);
                ProfileSelectionsModel selections = StartupSelections(live) with { ActivityType = exploreActivity ? ActivityType.ExploreActivity : ActivityType.Explorer };
                CreateRefillViewer(live, out Viewer viewer);
                double start = live.ClockTime;
                double startGameTime = live.GameTime;
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, session, Guid.NewGuid(), selections, token).ConfigureAwait(false);
                live.GamePaused = false;
                live.Update(0.25);
                live.GamePaused = true;
                Guid before = Mark();
                viewer.ShiftClockForLiveInput(36000);
                double forwardClock = start + 0.25 + 36000;
                Assert.AreEqual(forwardClock, live.ClockTime);
                Assert.AreEqual(startGameTime + 0.25, live.GameTime);
                Guid forward = Mark();
                string forwardSave = await SaveAsync("Forward", forward).ConfigureAwait(false);
                // No game step separates the two markers or the handoff from the next shift.
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                viewer.ShiftClockForLiveInput(-90000);
                double backwardsClock = forwardClock - 90000;
                Guid backward = Mark();
                string backwardSave = await SaveAsync("Backward", backward).ConfigureAwait(false);
                viewer.ShiftClockForLiveInput(0);
                live.GamePaused = false;
                live.Update(0.5);
                live.PlayerLocomotive.SetTrainBrakeValue(0.35f);
                live.Update(0.25);
                Guid destination = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                Assert.AreEqual(start + 0.25, (await ReplayAsync(before, 1).ConfigureAwait(false)).ClockTime);
                Simulation forwardReplay = await ReplayAsync(forward, 1).ConfigureAwait(false);
                Assert.AreEqual(forwardClock, forwardReplay.ClockTime);
                Assert.AreEqual(startGameTime + 0.25, forwardReplay.GameTime);
                Assert.AreEqual(backwardsClock, (await ReplayAsync(backward, 2).ConfigureAwait(false)).ClockTime);
                Simulation bound = await CommandLog.ReplayJournalFromBoundSaveAsync([root, successor], forwardSave, destination, session, InitializeAsync, token).ConfigureAwait(false);
                Assert.AreEqual(forwardClock, bound.ClockTime);
                Assert.AreEqual(0.75, bound.Log.ReplayRemainingSeconds);
                await CommandJournalRecovery.AdvanceToMarkerAsync(bound, token).ConfigureAwait(false);
                Assert.AreEqual(live.ClockTime, bound.ClockTime);
                Assert.AreEqual(live.GameTime, bound.GameTime);
                Assert.AreEqual(live.PlayerLocomotive.TrainBrakeController.CurrentValue, bound.PlayerLocomotive.TrainBrakeController.CurrentValue);

                await AssertRecoveryAsync(0.75, start + 0.25, 0.25).ConfigureAwait(false);
                await AssertRecoveryAsync(0.5, backwardsClock + 0.25, 0.5).ConfigureAwait(false);
                if (!exploreActivity)
                {
                    VerifierProcessResult result = await RunVerifierAsync(ResolveVerifierExecutable(), dataRoot, directory.FullName,
                        folder, 0.125, backwardsClock + 0.625, 0.35, false, profile, token).ConfigureAwait(false);
                    Assert.AreEqual(0, result.ExitCode, result.StandardOutput + result.StandardError);
                    using (JsonDocument report = JsonDocument.Parse(result.StandardOutput))
                    {
                        Assert.AreEqual("passed", report.RootElement.GetProperty("outcome").GetString());
                    }
                }

                string packPath = Path.Combine(directory.FullName, "Backward.savepack");
                string importedRoot = directory.CreateSubdirectory("Imported").FullName;
                await CommandLog.ExportCheckpointSavePackAsync(backwardSave, packPath, recoveryRoot, token).ConfigureAwait(false);
                await SavePackFile.ImportAsync(packPath, importedRoot, token).ConfigureAwait(false);
                string importedSave = Path.Combine(importedRoot, Path.GetFileName(backwardSave));
                Simulation portable = await CommandLog.ReplayBoundJournalMarkerAsync(importedSave, Path.Combine(importedRoot, "Sessions"), live.UserSettings.Name, true, InitializeAsync, token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToMarkerAsync(portable, token).ConfigureAwait(false);
                Assert.AreEqual(backwardsClock, portable.ClockTime);
                Assert.AreEqual(startGameTime + 0.25, portable.GameTime);

                File.Delete(root.JournalPath);
                File.Delete(successor.JournalPath);
                GameSaveState saved = await GameSaveFile.ReadAsync(backwardSave, token).ConfigureAwait(false);
                Simulation resumed = await InitializeAsync(selections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                Assert.AreEqual(backwardsClock, resumed.ClockTime);
                Assert.AreEqual(startGameTime + 0.25, saved.Metadata.GameTime);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task<string> SaveAsync(string name, Guid marker)
                {
                    string path = Path.Combine(directory.FullName, name + FileNameExtensions.SaveFile);
                    GameSaveState state = new GameSaveState
                    {
                        Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation, GameTime = live.GameTime },
                        Payload = new GameSavePayload
                        {
                            ProfileSelections = selections,
                            Simulator = await live.Snapshot().ConfigureAwait(false),
                            Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(live.PlayerLocomotive.Train), PlayerLocomotiveIndex = 0 },
                        },
                    };
                    byte[] digest = await GameSaveFile.PublishNewWithDigestAsync(path, state, token).ConfigureAwait(false);
                    await GameSaveFile.PublishMarkerTimelineLinkAsync(path, session, marker, digest, token).ConfigureAwait(false);
                    return path;
                }

                async Task<Simulation> ReplayAsync(Guid marker, int segment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, session, segment, InitializeAsync, token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return replay;
                }

                async Task AssertRecoveryAsync(double margin, double clock, double elapsed)
                {
                    (Simulation recovered, bool tornTail) = await CommandLog.RecoverCommandJournalAsync([root, successor], margin, InitializeAsync, token).ConfigureAwait(false);
                    Assert.IsFalse(tornTail);
                    await CommandJournalRecovery.AdvanceToCutoffAsync(recovered, token).ConfigureAwait(false);
                    Assert.AreEqual(clock, recovered.ClockTime);
                    Assert.AreEqual(startGameTime + elapsed, recovered.GameTime);
                }

                async Task<Simulation> InitializeAsync(ProfileSelectionsModel persisted, CancellationToken cancellationToken)
                {
                    if (!exploreActivity)
                        return await InitializeRetainedRecoveryAsync(live, persisted, cancellationToken).ConfigureAwait(false);
                    Simulation fresh = await Simulation.CreateAsync(live.UserSettings, live.RouteModel, cancellationToken).ConfigureAwait(false);
                    fresh.SetExploreThroughActivity(live.PlayerPath, fresh.RouteFolder.ContentFolder.ConsistFile(persisted.WagonSetId),
                        persisted.StartTime.ToTimeSpan(), persisted.Season, persisted.Weather);
                    fresh.GamePaused = false;
                    return fresh;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }
    }
}
