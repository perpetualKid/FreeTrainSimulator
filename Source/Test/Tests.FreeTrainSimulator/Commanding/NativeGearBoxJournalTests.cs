using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.PowerTransmissions;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task CabGearBoxReplayPreservesNativeShiftAcrossHandoffAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabGearBoxReplayPreservesNativeShiftAcrossHandoffAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-gearbox-journal-");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, TractionSwitchDevice.None, false, true, 3, null, string.Empty,
                    """
                    GearBoxNumberOfGears ( 2 )
                    GearBoxOperation ( Manual )
                    GearBoxMaxSpeedForGears ( 20mph 40mph )
                    GearBoxMaxTractiveForceForGears ( 20000N 10000N )
                    """).ConfigureAwait(false);
                live.UserSettings.Alerter = true;
                live.UserSettings.AlerterExternal = true;
                live.Log.SetLiveCabOccupancy(false);
                MSTSDieselLocomotive diesel = (MSTSDieselLocomotive)live.PlayerLocomotive;
                (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
                (string JournalPath, string BaselinePath) next = RetainedPair(directory.FullName, "next");
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath, sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                diesel.SetGearBoxValue(1);
                for (int step = 0; step < 20; step++)
                    live.Update(0.125);
                Assert.AreEqual(0, diesel.DieselEngines[0].GearBox.CurrentGearIndex);
                Assert.IsTrue(diesel.TrainControlSystem.VigilanceAlarm);

                diesel.SetGearBoxValue(1.8f);
                Assert.AreEqual(1.8f, diesel.GearBoxController.IntermediateValue);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, next.JournalPath, next.BaselinePath, token).ConfigureAwait(false);
                Guid before = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(before));
                diesel.SetGearBoxValue(diesel.GearBoxController.IntermediateValue + 0.3f);
                Assert.IsTrue(recording.RecordingActive);
                Guid pending = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(pending));
                Assert.AreEqual(0, diesel.DieselEngines[0].GearBox.CurrentGearIndex);
                Assert.IsTrue(diesel.DieselEngines[0].GearBox.ManualGearUp);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                live.Update(0.125);
                Guid shifted = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(shifted));
                Assert.AreEqual(1, diesel.DieselEngines[0].GearBox.CurrentGearIndex);
                Assert.IsFalse(diesel.TrainControlSystem.VigilanceAlarm);
                diesel.SetGearBoxValue(-0.2f);
                Assert.IsTrue(recording.RecordingActive);
                live.Update(0.125);
                Guid downshifted = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(downshifted));
                Assert.AreEqual(-1, diesel.DieselEngines[0].GearBox.CurrentGearIndex);

                diesel.StartGearBoxIncrease();
                live.Update(0.125);
                Guid held = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(held));
                Assert.AreEqual(0, diesel.DieselEngines[0].GearBox.CurrentGearIndex);
                Assert.AreEqual(1f, diesel.GearBoxController.UpdateValue);
                float heldSelector = diesel.GearBoxController.IntermediateValue;
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                diesel.StopGearBoxIncrease();
                Guid released = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(released));
                diesel.StartGearBoxDecrease();
                live.Update(0.125);
                diesel.StopGearBoxDecrease();
                Guid keyDownshifted = Guid.NewGuid();
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(keyDownshifted));
                Assert.AreEqual(-1, diesel.DieselEngines[0].GearBox.CurrentGearIndex);
                float downSelector = diesel.GearBoxController.IntermediateValue;
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                foreach (int start in new[] { 1, 2 })
                {
                    await AssertMarkerAsync(before, start, 1, 1.8f, 0, true).ConfigureAwait(false);
                    await AssertMarkerAsync(pending, start, 2, 2, 0, null).ConfigureAwait(false);
                    await AssertMarkerAsync(shifted, start, 2, 2, 1, false).ConfigureAwait(false);
                    await AssertMarkerAsync(downshifted, start, 0, 0, -1, false).ConfigureAwait(false);
                    await AssertMarkerAsync(held, start, 1, heldSelector, 0, false).ConfigureAwait(false);
                    await AssertMarkerAsync(released, start, 1, heldSelector, 0, false).ConfigureAwait(false);
                    await AssertMarkerAsync(keyDownshifted, start, 0, downSelector, -1, false).ConfigureAwait(false);
                }

                async Task AssertMarkerAsync(Guid marker, int startSegment, int notch, float selector, int gear, bool? alarm)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, next], marker, sessionId, startSegment, (selections, cancellation) => InitializeRetainedRecoveryAsync(live, selections, cancellation), token).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(replay, token).ConfigureAwait(false);
                    MSTSDieselLocomotive player = (MSTSDieselLocomotive)replay.PlayerLocomotive;
                    Assert.AreEqual(notch, player.GearBoxController.NotchIndex);
                    Assert.AreEqual(selector, player.GearBoxController.IntermediateValue);
                    Assert.AreEqual(gear, player.DieselEngines[0].GearBox.CurrentGearIndex);
                    Assert.AreEqual((float)notch, player.GearBoxController.CurrentValue);
                    if (alarm.HasValue)
                        Assert.AreEqual(alarm.Value, player.TrainControlSystem.VigilanceAlarm);
                    if (marker == pending)
                        Assert.IsTrue(player.DieselEngines[0].GearBox.ManualGearUp);
                    Assert.AreEqual(marker == held ? 1f : 0f, player.GearBoxController.UpdateValue);
                    if (marker == held)
                    {
                        Assert.IsTrue(replay.Log.ReplayOwnsInput);
                        if (startSegment == 1)
                            player.StopGearBoxDecrease(); // Either release stops the shared controller motion.
                        else
                            player.SetGearBoxValue(2f);
                        Assert.AreEqual(0f, player.GearBoxController.UpdateValue);
                        Assert.IsFalse(replay.Log.ReplayOwnsInput);
                        replay.Update(0.125);
                        Assert.AreEqual(startSegment == 1 ? heldSelector : 2f, player.GearBoxController.IntermediateValue);
                    }
                }
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }
        }

        [TestMethod]
        public async Task GearBoxJournalBaselineRejectsReleasedMechanicalShiftAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(GearBoxJournalBaselineRejectsReleasedMechanicalShiftAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mechanical-shift-");
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, TractionSwitchDevice.None, false, false, 3, null, string.Empty,
                    """
                    ORTSDieselTransmissionType ( Mechanic )
                    ORTSGearBoxType ( B )
                    GearBoxNumberOfGears ( 2 )
                    GearBoxOperation ( Manual )
                    GearBoxMaxSpeedForGears ( 20mph 40mph )
                    GearBoxMaxTractiveForceForGears ( 20000N 10000N )
                    """).ConfigureAwait(false);
                MSTSDieselLocomotive diesel = (MSTSDieselLocomotive)live.PlayerLocomotive;
                GearBox gearBox = diesel.DieselEngines[0].GearBox;
                Assert.AreEqual(DieselTransmissionType.Mechanic, diesel.DieselTransmissionType);
                Assert.AreEqual(GearBoxType.B, gearBox.GearBoxType);
                (string activeJournal, string activeBaseline) = RetainedPair(directory.FullName, "active");
                CommandJournalRecording active = await live.Log.StartRecoverableCommandJournalRecordingAsync(activeJournal, activeBaseline,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                try
                {
                    diesel.StartGearBoxIncrease();
                    Assert.IsFalse(active.RecordingActive, "Unsupported mechanical gear input must not leave the journal active.");
                    diesel.StopGearBoxIncrease();
                }
                finally
                {
                    await active.StopAsync().ConfigureAwait(false);
                }
                Assert.AreEqual(0f, diesel.GearBoxController.UpdateValue);
                Assert.IsTrue(gearBox.ManualGearChange, "The released key still has a pending native shift.");

                (string journalPath, string baselinePath) = RetainedPair(directory.FullName, "refused");
                InvalidOperationException error = await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () =>
                {
                    CommandJournalRecording unexpected = await live.Log.StartRecoverableCommandJournalRecordingAsync(journalPath, baselinePath, Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                    await unexpected.StopAsync().ConfigureAwait(false);
                }).ConfigureAwait(false);
                Assert.Contains("active mechanical gearbox shift", error.Message);
                Assert.IsFalse(File.Exists(baselinePath));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }
    }
}