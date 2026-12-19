using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.Controllers;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false, true)]
        [DataRow(true, true)]
        [DataRow(false, false)]
        [DataRow(true, false)]
        public async Task CabMultiPositionJournalReplaysSpringReturnAsync(bool immediate, bool engagesAuto)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabMultiPositionJournalReplaysSpringReturnAsync), [immediate, engagesAuto], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-mpc-journal-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "root");
            (string JournalPath, string BaselinePath) successor = RetainedPair(directory.FullName, "successor");
            CommandJournalRecording recording = null;
            try
            {
                string spring = immediate ? "SpringLoadedBackwardsImmediately" : "SpringLoadedBackwards";
                Simulation live = await CreateBrakeJournalExploreAsync(true, false, false, false, $$"""

                    ORTSCruiseControl (
                        ControllerCruiseControlLogic ( SpeedOnly )
                        ForceRegulatorAutoWhenNonZeroSpeedSelected ( {{(engagesAuto ? 1 : 0)}} )
                        NominalSpeedStep ( 9 )
                        Options ( "regulatormanual, regulatorauto, selectorparking, selectorneutral, selectoron, selectorstart" )
                    )
                    ORTSMultiPositionController (
                        ControllerBinding ( SelectedSpeed )
                        Positions (
                            Position ( ThrottleIncrease {{spring}} Increase )
                            Position ( Neutral Default Neutral )
                            Position ( ThrottleDecrease SpringLoadedForwards Decrease )
                        )
                    )
                    """, string.Empty, token).ConfigureAwait(false);
                CabViewDiscreteRenderer cab = CreateCab(live);
                MultiPositionController controller = Controller(live);
                Assert.AreEqual(CruiseControllerBinding.SelectedSpeed, controller.ControllerBinding);
                Guid session = Guid.NewGuid();
                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    session, Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                cab.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                live.Update(0.125);
                double actionClock = live.ClockTime;
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, successor.JournalPath, successor.BaselinePath, token).ConfigureAwait(false);

                Guid before = Mark();
                cab.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                cab.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(75, 0));
                cab.HandleUserInput(GenericButtonEventType.Down, Point.Zero, Vector2.Zero);
                Guid held = Mark();
                SpeedRegulatorMode expectedMode = engagesAuto ? SpeedRegulatorMode.Auto : SpeedRegulatorMode.Manual;
                Assert.AreEqual(expectedMode, live.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(engagesAuto ? SpeedSelectorMode.On : SpeedSelectorMode.Neutral, live.PlayerLocomotive.CruiseControl.SpeedSelectorMode);
                Assert.IsTrue(controller.StateChanged);
                Assert.AreEqual(CruiseControllerPosition.ThrottleIncrease, (await controller.Snapshot().ConfigureAwait(false)).CurrentPosition);

                if (!engagesAuto)
                    live.Update(0.125);
                float throttleAtRelease = live.PlayerLocomotive.ThrottleController.CurrentValue;
                if (!engagesAuto)
                    Assert.IsGreaterThan(0f, throttleAtRelease);

                cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                Guid released = Mark();
                Assert.IsFalse(controller.StateChanged);
                Assert.AreEqual(!immediate, (await controller.Snapshot().ConfigureAwait(false)).CheckNeutral);
                string savePath = Path.Combine(directory.FullName, "released" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(savePath, new GameSaveState
                {
                    Metadata = new GameSaveHeader { Path = live.PathName, InitialLocation = live.InitialLocation },
                    Payload = new GameSavePayload
                    {
                        ProfileSelections = StartupSelections(live),
                        Viewer = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(live.PlayerLocomotive.Train), PlayerLocomotiveIndex = 0 },
                        Simulator = await live.Snapshot().ConfigureAwait(false),
                    },
                }, token).ConfigureAwait(false);
                live.Update(0.125);
                Guid firstStep = Mark();
                float speed = live.PlayerLocomotive.CruiseControl.SelectedSpeedMpS;
                float throttle = live.PlayerLocomotive.ThrottleController.CurrentValue;
                float deliveredThrottle = live.PlayerLocomotive.ThrottlePercent;
                if (engagesAuto)
                {
                    if (immediate)
                        Assert.AreEqual(0f, speed);
                    else
                        Assert.IsGreaterThan(0f, speed);
                }
                else if (immediate)
                    Assert.AreEqual(throttleAtRelease, throttle);
                else
                    Assert.IsGreaterThan(throttleAtRelease, throttle);
                live.Update(0.125);
                live.Update(0.125);
                Assert.AreEqual(CruiseControllerPosition.Neutral, controller.ControllerPosition);
                float throttleBeforeDecrease = live.PlayerLocomotive.ThrottleController.CurrentValue;
                cab.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(-90, 0));
                Assert.AreEqual(CruiseControllerPosition.ThrottleDecrease, (await controller.Snapshot().ConfigureAwait(false)).CurrentPosition);
                cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                live.Update(0.125);
                live.Update(0.125);
                live.Update(0.125);
                Guid settled = Mark();
                float settledThrottle = live.PlayerLocomotive.ThrottleController.CurrentValue;
                if (!engagesAuto)
                    Assert.IsLessThan(throttleBeforeDecrease, settledThrottle);
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.BaselinePath));
                Guid? overshootRelease = null;
                float overshootThrottle = 0;
                if (!engagesAuto)
                {
                    cab.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(75, 0));
                    for (int step = 0; step < 60 && live.PlayerLocomotive.ThrottleController.CurrentValue < 1; step++)
                        live.Update(0.125);
                    overshootThrottle = live.PlayerLocomotive.ThrottleController.CurrentValue;
                    Assert.IsGreaterThan(1f, overshootThrottle, "The native smooth throttle can overshoot on its final increment.");
                    cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    overshootRelease = Mark();
                }
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                Simulation beforeReplay = await Replay(before, 1).ConfigureAwait(false);
                Assert.IsFalse(Controller(beforeReplay).StateChanged);
                Assert.AreEqual(SpeedRegulatorMode.Manual, beforeReplay.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Simulation heldReplay = await Replay(held, 2).ConfigureAwait(false);
                Assert.IsTrue(Controller(heldReplay).StateChanged);
                Assert.AreEqual(CruiseControllerPosition.ThrottleIncrease, (await Controller(heldReplay).Snapshot().ConfigureAwait(false)).CurrentPosition);
                CabViewDiscreteRenderer replayCab = CreateCab(heldReplay);
                replayCab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                Assert.IsTrue(heldReplay.Log.ReplayOwnsInput);
                Assert.IsTrue(Controller(heldReplay).StateChanged);
                heldReplay.Log.TakeOverReplay();
                Assert.IsFalse(Controller(heldReplay).StateChanged);
                Assert.AreEqual(!immediate, (await Controller(heldReplay).Snapshot().ConfigureAwait(false)).CheckNeutral);

                Simulation releasedReplay = await Replay(released, 1).ConfigureAwait(false);
                ControllerSaveState releasedState = await Controller(releasedReplay).Snapshot().ConfigureAwait(false);
                Assert.IsFalse(releasedState.StateChanged);
                Assert.AreEqual(!immediate, releasedState.CheckNeutral);
                Simulation firstStepReplay = await Replay(firstStep, 1).ConfigureAwait(false);
                Assert.AreEqual(expectedMode, firstStepReplay.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(speed, firstStepReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(throttle, firstStepReplay.PlayerLocomotive.ThrottleController.CurrentValue);
                Assert.AreEqual(deliveredThrottle, firstStepReplay.PlayerLocomotive.ThrottlePercent);
                Simulation settledReplay = await Replay(settled, 2).ConfigureAwait(false);
                Assert.AreEqual(CruiseControllerPosition.Neutral, Controller(settledReplay).ControllerPosition);
                Assert.AreEqual(live.PlayerLocomotive.CruiseControl.SelectedSpeedMpS, settledReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(settledThrottle, settledReplay.PlayerLocomotive.ThrottleController.CurrentValue);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => settledReplay.Log.BranchRecoveredCommandJournalAsync(refused.JournalPath, refused.BaselinePath, Guid.NewGuid(), token)).ConfigureAwait(false);
                Assert.IsTrue(settledReplay.Log.ReplayOwnsInput);
                Assert.IsFalse(File.Exists(refused.JournalPath));

                (Simulation cutoff, _) = await CommandLog.RecoverCommandJournalAsync([root, successor], live.ClockTime - actionClock,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(cutoff, token).ConfigureAwait(false);
                Assert.AreEqual(actionClock, cutoff.ClockTime);
                Assert.AreEqual(SpeedRegulatorMode.Manual, cutoff.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(CruiseControllerPosition.Neutral, Controller(cutoff).ControllerPosition);
                Assert.IsFalse(Controller(cutoff).StateChanged);

                Simulation changed = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], held, session, 2,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                Controller(changed).ControllerId++;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changed, token)).ConfigureAwait(false);
                Assert.AreEqual(SpeedRegulatorMode.Manual, changed.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.IsFalse(Controller(changed).StateChanged);
                if (overshootRelease.HasValue)
                {
                    Simulation overshootReplay = await Replay(overshootRelease.Value, 2).ConfigureAwait(false);
                    Assert.AreEqual(overshootThrottle, overshootReplay.PlayerLocomotive.ThrottleController.CurrentValue);
                    Assert.IsFalse(Controller(overshootReplay).StateChanged);

                    Simulation wrongThrottle = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], held, session, 2,
                        (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                    wrongThrottle.PlayerLocomotive.SetThrottlePercent(25);
                    CruiseControllerPosition detentBefore = (await Controller(wrongThrottle).Snapshot().ConfigureAwait(false)).CurrentPosition;
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(wrongThrottle, token)).ConfigureAwait(false);
                    Assert.AreEqual(detentBefore, (await Controller(wrongThrottle).Snapshot().ConfigureAwait(false)).CurrentPosition);
                    Assert.IsFalse(Controller(wrongThrottle).StateChanged);
                }

                File.Delete(root.JournalPath);
                File.Delete(successor.JournalPath);
                GameSaveState saved = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.Payload.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Metadata.Path, saved.Metadata.InitialLocation);
                await resumed.Restore(saved.Payload.Simulator).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.Payload.Viewer.PlayerTrainIndex].Cars[saved.Payload.Viewer.PlayerLocomotiveIndex];
                Assert.AreEqual(!immediate, (await Controller(resumed).Snapshot().ConfigureAwait(false)).CheckNeutral);
                resumed.Update(0.125);
                Assert.AreEqual(speed, resumed.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Assert.AreEqual(throttle, resumed.PlayerLocomotive.ThrottleController.CurrentValue);

                Guid Mark()
                {
                    Guid marker = Guid.NewGuid();
                    Assert.IsTrue(live.Log.CaptureJournalSaveMarker(marker));
                    return marker;
                }

                async Task<Simulation> Replay(Guid marker, int segment)
                {
                    Simulation replay = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], marker, session, segment,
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

            static MultiPositionController Controller(Simulation simulator) => simulator.PlayerLocomotive.MultiPositionControllers[0];

            static CabViewDiscreteRenderer CreateCab(Simulation simulator)
            {
                CreateRefillViewer(simulator, out Viewer viewer);
                return CreateCabPointerControl(viewer, CabViewControlType.Orts_Multi_Position_Controller, CabViewControlStyle.None, out _);
            }
        }
    }
}