using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;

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
        private const string CruiseInputFixture = """

            ORTSCruiseControl (
                MaxForceSteps ( 8 )
                MaxForceSelectorIsDiscrete ( 1 )
                HasProportionalSpeedSelector ( 1 )
                EnableSelectedSpeedSelectionWhenManualModeSet ( 1 )
                SpeedSelectorStepTimeSeconds ( 0.5 )
                NominalSpeedStep ( 9 )
                Options ( "regulatormanual, regulatorauto, selectorparking, selectorneutral, selectoron, selectorstart" )
            )
            """;

        [TestMethod]
        public async Task CruiseHeldSpeedReplaysAcrossSettledHandoffWithNativeCadenceAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseHeldSpeedReplaysAcrossSettledHandoffWithNativeCadenceAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-held-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, CruiseInputFixture, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                CruiseControl cruise = locomotive.CruiseControl;
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                live.Log.SetCruiseControlInput(locomotive, CruiseControlAction.IncreaseSpeedReleased, () => Assert.Fail("Unmatched release claimed input."));
                Apply(CruiseControlAction.IncreaseSpeedPressed);
                live.Log.SetCruiseControlInput(locomotive, CruiseControlAction.IncreaseSpeedPressed, () => Assert.Fail("Duplicate press claimed input."));
                for (int step = 0; step < 4; step++)
                    live.Update(0.125);
                float heldSpeed = cruise.SelectedSpeedMpS;
                Assert.IsGreaterThan(0f, heldSpeed);
                Guid held = Mark();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(successor.JournalPath));
                Apply(CruiseControlAction.IncreaseSpeedReleased);
                live.Update(0.125);
                live.Update(0.125);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                Apply(CruiseControlAction.DecreaseSpeedPressed);
                live.Update(0.125);
                Assert.AreEqual(heldSpeed, cruise.SelectedSpeedMpS);
                Guid beforeRepeat = Mark();
                live.Update(0.125);
                Assert.AreEqual(0f, cruise.SelectedSpeedMpS);
                Apply(CruiseControlAction.DecreaseSpeedReleased);
                Guid afterRepeat = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Simulation heldReplay = await Replay(held, 1).ConfigureAwait(false);
                Assert.AreEqual(heldSpeed, heldReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                heldReplay.Log.SetCruiseControlInput(heldReplay.PlayerLocomotive, CruiseControlAction.IncreaseSpeedReleased,
                    () => Assert.Fail("Live release claimed a replay-owned speed hold."));
                heldReplay.Log.SetCruiseControlInput(heldReplay.PlayerLocomotive, CruiseControlAction.IncreaseSpeedPressed, heldReplay.Log.TakeOverReplay);
                Assert.IsFalse(heldReplay.Log.ReplayOwnsInput, "A fresh press must take over the same replay-held control.");
                heldReplay.Log.SetCruiseControlInput(heldReplay.PlayerLocomotive, CruiseControlAction.IncreaseSpeedReleased, () => { });
                for (int step = 0; step < 4; step++)
                    heldReplay.Update(0.125);
                Assert.AreEqual(heldSpeed, heldReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

                Assert.AreEqual(heldSpeed, (await Replay(beforeRepeat, 2).ConfigureAwait(false)).PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(0f, (await Replay(afterRepeat, 2).ConfigureAwait(false)).PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(0f, (await Replay(afterRepeat, 1).ConfigureAwait(false)).PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

                void Apply(CruiseControlAction action) => live.Log.SetCruiseControlInput(locomotive, action, () => { });

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task<Simulation> Replay(Guid marker, int startSegment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, startSegment,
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

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task CruiseHeldForceAndExplicitModesReplayExactEdgesAsync(bool percentUnits)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CruiseHeldForceAndExplicitModesReplayExactEdgesAsync), [percentUnits], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-cruise-modes-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                string equipment = percentUnits ? CruiseInputFixture.Replace("MaxForceSteps", "MaxForcePercentUnits ( 1 ) MaxForceSteps", StringComparison.Ordinal) : CruiseInputFixture;
                Simulation live = await CreateBrakeJournalExploreAsync(false, false, false, false, equipment, string.Empty, token).ConfigureAwait(false);
                MSTSLocomotive locomotive = live.PlayerLocomotive;
                CruiseControl cruise = locomotive.CruiseControl;
                cruise.SpeedRegulatorModeIncrease();
                cruise.CalculateRequiredForce(0.125, 0);
                cruise.SpeedRegulatorModeDecrease();
                Assert.AreEqual(SpeedRegulatorMode.Manual, cruise.SpeedRegulatorMode);
                Assert.IsTrue((await cruise.Snapshot().ConfigureAwait(false)).ForceControlInitialized);
                Guid sessionId = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    sessionId, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);

                live.Log.SetCruiseControlInput(locomotive, CruiseControlAction.DecreaseRegulatorMode, () => Assert.Fail("Manual lower limit claimed input."));
                Apply(CruiseControlAction.IncreaseRegulatorMode);
                Assert.AreEqual(SpeedRegulatorMode.Auto, cruise.SpeedRegulatorMode);
                Guid automatic = Mark();
                Apply(CruiseControlAction.DecreaseRegulatorMode);
                Apply(CruiseControlAction.IncreaseSelectorModePressed);
                Assert.AreEqual(SpeedSelectorMode.On, cruise.SpeedSelectorMode);
                live.Log.SetCruiseControlInput(locomotive, CruiseControlAction.IncreaseSelectorModeReleased, () => Assert.Fail("Releasing On claimed input."));
                Apply(CruiseControlAction.IncreaseSelectorModePressed);
                Assert.AreEqual(SpeedSelectorMode.Start, cruise.SpeedSelectorMode);
                Guid selectorStart = Mark();
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Apply(CruiseControlAction.IncreaseSelectorModeReleased);
                Apply(CruiseControlAction.DecreaseSelectorMode);
                Assert.AreEqual(SpeedSelectorMode.Neutral, cruise.SpeedSelectorMode);

                Apply(CruiseControlAction.IncreaseForcePressed);
                live.Update(0.125);
                float increasedForce = cruise.SelectedMaxAccelerationPercent;
                Assert.IsGreaterThan(0f, increasedForce);
                Guid forceHeld = Mark();
                Apply(CruiseControlAction.IncreaseForceReleased);
                Apply(CruiseControlAction.DecreaseForcePressed);
                Apply(CruiseControlAction.DecreaseForceReleased);
                Guid tapped = Mark();
                Assert.AreEqual(increasedForce, cruise.SelectedMaxAccelerationPercent);
                Apply(CruiseControlAction.DecreaseForcePressed);
                live.Update(0.125);
                Guid? repeated = null;
                if (percentUnits)
                {
                    Assert.AreEqual(100f, cruise.SelectedMaxAccelerationPercent, "Preserve the native legacy percentage calculation.");
                    Apply(CruiseControlAction.DecreaseForcePressed); // In percentage mode, a second press re-seeds the accumulator.
                    repeated = Mark();
                }
                else
                {
                    Assert.IsLessThan(increasedForce, cruise.SelectedMaxAccelerationPercent);
                }
                Apply(CruiseControlAction.DecreaseForceReleased);
                Guid forceReduced = Mark();
                float settledForce = cruise.SelectedMaxAccelerationPercent;
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);
                Guid afterHandoff = Mark();
                live.Log.AdjustCruiseFromCab(locomotive, false, true, -1, 36, () => Assert.Fail("A speed adjustment at zero claimed input."));
                live.Log.AdjustCruiseFromCab(locomotive, false, true, 0.5f, 36, () => { });
                live.Log.AdjustCruiseFromCab(locomotive, true, false, 1, 1, () => { });
                Assert.AreEqual(5f, cruise.SelectedSpeedMpS, 0.001f);
                Assert.IsGreaterThan(increasedForce, cruise.SelectedMaxAccelerationPercent);
                live.Update(0.125);
                float adjustedForce = cruise.SelectedMaxAccelerationPercent;
                Guid cabAdjusted = Mark();
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);

                Assert.AreEqual(SpeedRegulatorMode.Auto, (await Replay(automatic).ConfigureAwait(false)).PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Simulation selectorReplay = await Replay(selectorStart).ConfigureAwait(false);
                Assert.AreEqual(SpeedSelectorMode.Start, selectorReplay.PlayerLocomotive.CruiseControl.SpeedSelectorMode);
                await cruise.Restore(await selectorReplay.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).ConfigureAwait(false);
                Assert.AreEqual(SpeedSelectorMode.On, cruise.SpeedSelectorMode, "A snapshot has no physical owner for selector Start.");
                selectorReplay.Log.SetCruiseControlInput(selectorReplay.PlayerLocomotive, CruiseControlAction.IncreaseSelectorModeReleased,
                    () => Assert.Fail("Live release claimed the replay-owned selector."));
                selectorReplay.Log.SetCruiseControlInput(selectorReplay.PlayerLocomotive, CruiseControlAction.DecreaseSelectorMode, selectorReplay.Log.TakeOverReplay);
                Assert.AreEqual(SpeedSelectorMode.Neutral, selectorReplay.PlayerLocomotive.CruiseControl.SpeedSelectorMode,
                    "Resolve the live decrement again after takeover springs Start back to On.");

                Simulation forceReplay = await Replay(forceHeld).ConfigureAwait(false);
                Assert.AreEqual(increasedForce, forceReplay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                await cruise.Restore(await forceReplay.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).ConfigureAwait(false);
                cruise.Update(0.125);
                Assert.AreEqual(increasedForce, cruise.SelectedMaxAccelerationPercent, "An unowned force hold must not advance after restore.");
                forceReplay.Log.TakeOverReplay();
                Assert.IsFalse((await forceReplay.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).MaxForceIncreasing,
                    "Takeover must release the replay-owned force hold.");
                for (int step = 0; step < 8; step++)
                    forceReplay.Update(0.125);
                Assert.AreEqual(increasedForce, forceReplay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                Simulation reducedReplay = await Replay(forceReduced).ConfigureAwait(false);
                CruiseControl tappedCruise = (await Replay(tapped).ConfigureAwait(false)).PlayerLocomotive.CruiseControl;
                Assert.AreEqual(increasedForce, tappedCruise.SelectedMaxAccelerationPercent);
                Assert.IsFalse((await tappedCruise.Snapshot().ConfigureAwait(false)).MaxForceDecreasing);
                if (repeated.HasValue)
                {
                    FieldInfo accumulator = typeof(CruiseControl).GetField("speedRegulatorIntermediateValue", BindingFlags.Instance | BindingFlags.NonPublic);
                    Assert.AreEqual((double)increasedForce, (double)accumulator.GetValue(tappedCruise), "Replay must apply the tap's press before release.");
                    Simulation repeatedReplay = await Replay(repeated.Value).ConfigureAwait(false);
                    CruiseControl repeatedCruise = repeatedReplay.PlayerLocomotive.CruiseControl;
                    Assert.AreEqual(100d, (double)accumulator.GetValue(repeatedCruise), "Replay must retain the repeated press that re-seeds the accumulator.");
                    Assert.IsTrue((await repeatedCruise.Snapshot().ConfigureAwait(false)).MaxForceDecreasing);
                    repeatedReplay.Log.SetCruiseControlInput(repeatedReplay.PlayerLocomotive, CruiseControlAction.DecreaseForceReleased,
                        () => Assert.Fail("A live release must not claim the replay-owned decrement."));
                    Assert.IsTrue((await repeatedCruise.Snapshot().ConfigureAwait(false)).MaxForceDecreasing);
                    repeatedReplay.Log.TakeOverReplay();
                    Assert.IsFalse((await repeatedCruise.Snapshot().ConfigureAwait(false)).MaxForceDecreasing);
                }
                Assert.AreEqual(settledForce, reducedReplay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                Assert.AreEqual(SpeedRegulatorMode.Manual, reducedReplay.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(SpeedSelectorMode.Neutral, reducedReplay.PlayerLocomotive.CruiseControl.SpeedSelectorMode);
                Simulation retained = await ReplayFrom(afterHandoff, 2).ConfigureAwait(false);
                Assert.IsTrue((await retained.PlayerLocomotive.CruiseControl.Snapshot().ConfigureAwait(false)).ForceControlInitialized);
                Assert.AreEqual(settledForce, retained.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                Simulation adjustedReplay = await Replay(cabAdjusted).ConfigureAwait(false);
                Simulation adjustedRetained = await ReplayFrom(cabAdjusted, 2).ConfigureAwait(false);
                Assert.AreEqual(5f, adjustedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS, 0.001f);
                Assert.AreEqual(adjustedForce, adjustedReplay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);
                Assert.AreEqual(adjustedReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS, adjustedRetained.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(adjustedReplay.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent, adjustedRetained.PlayerLocomotive.CruiseControl.SelectedMaxAccelerationPercent);

                void Apply(CruiseControlAction action) => live.Log.SetCruiseControlInput(locomotive, action, () => { });

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                Task<Simulation> Replay(Guid marker) => ReplayFrom(marker, 1);

                async Task<Simulation> ReplayFrom(Guid marker, int startSegment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, sessionId, startSegment,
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