using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false, false)]
        [DataRow(false, true)]
        [DataRow(true, false)]
        [DataRow(true, true)]
        public async Task CruiseAuxiliaryControlsReplayFromOriginAndRetainedCutAsync(bool imperial, bool nonzeroZone)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseAuxiliaryControlsReplayFromOriginAndRetainedCutAsync), [imperial, nonzeroZone], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-auxiliary-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
            CommandJournalRecording recording = null;
            try
            {
                string engine = imperial ? CruiseInputFixture.Replace("MaxForceSteps", "SpeedIsMpH ( 1 ) MaxForceSteps", StringComparison.Ordinal) : CruiseInputFixture;
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, engine, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive cab = live.PlayerLocomotive;
                CruiseControl cruise = cab.CruiseControl;
                Guid session = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                Apply(CruiseAuxiliaryAction.ToggleTrainType, false, 0);
                Assert.AreEqual(TrainCategory.Freight, cab.SelectedTrainType);
                if (nonzeroZone)
                    live.Log.SetDirectCruiseInput(cab, DirectCruiseAction.IncreaseAxles, null, () => { });
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                live.Log.SetCruiseControlInput(cab, CruiseControlAction.IncreaseRegulatorMode, () => { });
                Apply(CruiseAuxiliaryAction.DeltaSpeed, true, 10);
                AssertSpeed(cruise, 10);
                Apply(CruiseAuxiliaryAction.DeltaSpeed, false, 10);
                AssertSpeed(cruise, 20);
                Apply(CruiseAuxiliaryAction.RestrictedSpeedZone, false, 0);
                Apply(CruiseAuxiliaryAction.DeltaSpeed, true, -5);
                AssertSpeed(cruise, 15);
                live.Log.ApplyCruiseAuxiliaryInput(cab, CruiseAuxiliaryAction.RestrictedSpeedZone, false, 0, () => Assert.Fail("Reactivation claimed input."));
                Apply(CruiseAuxiliaryAction.DeltaSpeed, false, -5);
                AssertSpeed(cruise, 15);
                Guid zone = Mark();
                CruiseControlSaveState active = await cruise.Snapshot().ConfigureAwait(false);
                Assert.IsTrue(active.RestrictedRegionOdometerEnabled);
                if (nonzeroZone)
                    Assert.IsGreaterThan(0d, active.RestrictedRegionOdometerValue);
                else
                    Assert.AreEqual(0d, active.RestrictedRegionOdometerValue);
                Assert.AreEqual(ExpectedSpeed(20), active.RestrictedRegionSelectedSpeed, 0.001f);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording,
                    refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.JournalPath));

                string savePath = Path.Combine(directory.FullName, "zone" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(savePath, new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = StartupSelections(live),
                        Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(cab.Train), PlayerLocomotiveIndex = 0 },
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                    },
                }, token).ConfigureAwait(false);
                live.Update(0.125);
                Assert.AreEqual(nonzeroZone, (await cruise.Snapshot().ConfigureAwait(false)).RestrictedRegionOdometerEnabled);
                Apply(CruiseAuxiliaryAction.ZeroSpeed, true, 0);
                AssertSpeed(cruise, 0);
                Guid zero = Mark();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording,
                    refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Apply(CruiseAuxiliaryAction.ZeroSpeed, false, 0);
                Apply(CruiseAuxiliaryAction.ToggleTrainType, false, 0);
                Guid end = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation mismatched = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], zone, session, 2,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                mismatched.PlayerLocomotive.ChangeTrainTypePaxCargo();
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(mismatched, token)).ConfigureAwait(false);
                AssertSpeed(mismatched.PlayerLocomotive.CruiseControl, 0);

                foreach (int start in new[] { 1, 2 })
                {
                    Simulation atZone = await Replay(zone, start).ConfigureAwait(false);
                    Assert.AreEqual(TrainCategory.Freight, atZone.PlayerLocomotive.SelectedTrainType);
                    CruiseControlSaveState replayZone = await atZone.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false);
                    Assert.IsTrue(replayZone.RestrictedRegionOdometerEnabled);
                    Assert.AreEqual(active.RestrictedRegionOdometerValue, replayZone.RestrictedRegionOdometerValue);
                    Assert.AreEqual(active.RestrictedRegionSelectedSpeed, replayZone.RestrictedRegionSelectedSpeed);
                    AssertSpeed(atZone.PlayerLocomotive.CruiseControl, 15);
                    Simulation atEnd = await Replay(end, start).ConfigureAwait(false);
                    Assert.AreEqual(TrainCategory.Passenger, atEnd.PlayerLocomotive.SelectedTrainType);
                    Assert.AreEqual(nonzeroZone, (await atEnd.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).RestrictedRegionOdometerEnabled);
                    AssertSpeed(atEnd.PlayerLocomotive.CruiseControl, 0);
                }

                Simulation held = await Replay(zero, 2).ConfigureAwait(false);
                held.Log.ApplyCruiseAuxiliaryInput(held.PlayerLocomotive, CruiseAuxiliaryAction.ZeroSpeed, false, 0, () => Assert.Fail("Live release claimed replay."));
                held.Log.ApplyCruiseAuxiliaryInput(held.PlayerLocomotive, CruiseAuxiliaryAction.ZeroSpeed, true, 0, held.Log.TakeOverReplay);
                Assert.IsFalse(held.Log.ReplayOwnsInput);
                AssertSpeed(held.PlayerLocomotive.CruiseControl, 0);

                File.Delete(root.JournalPath);
                File.Delete(successor.JournalPath);
                GameSaveState saved = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.Payload.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                Assert.AreEqual(TrainCategory.Freight, resumed.PlayerLocomotive.SelectedTrainType);
                CruiseControlSaveState restoredZone = await resumed.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false);
                Assert.IsTrue(restoredZone.RestrictedRegionOdometerEnabled);
                Assert.AreEqual(active.RestrictedRegionOdometerValue, restoredZone.RestrictedRegionOdometerValue);
                Assert.AreEqual(active.RestrictedRegionSelectedSpeed, restoredZone.RestrictedRegionSelectedSpeed);
                resumed.Update(0.125);
                Assert.AreEqual(nonzeroZone, (await resumed.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).RestrictedRegionOdometerEnabled);
                AssertSpeed(resumed.PlayerLocomotive.CruiseControl, 15);

                float ExpectedSpeed(float value) => imperial ? value * 0.44704f : value / 3.6f;
                void AssertSpeed(CruiseControl target, float value) => Assert.AreEqual(ExpectedSpeed(value), target.SelectedSpeedMpS, 0.001f);
                void Apply(CruiseAuxiliaryAction action, bool pressed, float delta) => live.Log.ApplyCruiseAuxiliaryInput(cab, action, pressed, delta, () => { });
                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }
                async Task<Simulation> Replay(Guid marker, int start)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, session, start,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    return replay;
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(true);
            }
        }
    }
}
