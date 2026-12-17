using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.State;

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
        [DataRow(false)]
        [DataRow(true)]
        public async Task CabMultiPositionJournalReplaysSpringReturnAsync(bool immediate)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabMultiPositionJournalReplaysSpringReturnAsync), [immediate], TestContext).ConfigureAwait(false))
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
                        ForceRegulatorAutoWhenNonZeroSpeedSelected ( 1 )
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
                Assert.AreEqual(SpeedRegulatorMode.Auto, live.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.AreEqual(SpeedSelectorMode.On, live.PlayerLocomotive.CruiseControl.SpeedSelectorMode);
                Assert.IsTrue(controller.StateChanged);
                Assert.AreEqual(CruiseControllerPosition.ThrottleIncrease, (await controller.Snapshot().ConfigureAwait(false)).CurrentPosition);

                cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                Guid released = Mark();
                Assert.IsFalse(controller.StateChanged);
                Assert.AreEqual(!immediate, (await controller.Snapshot().ConfigureAwait(false)).CheckNeutral);
                string savePath = Path.Combine(directory.FullName, "released" + FileNameExtensions.SaveFile);
                await GameSaveFile.PublishNewAsync(savePath, new GameSaveState
                {
                    Path = live.PathName,
                    InitialLocation = live.InitialLocation,
                    ProfileSelections = StartupSelections(live),
                    ViewerSaveState = new ViewerSaveState { PlayerTrainIndex = live.Trains.IndexOf(live.PlayerLocomotive.Train), PlayerLocomotiveIndex = 0 },
                    SimulatorSaveState = await live.Snapshot().ConfigureAwait(false),
                }, token).ConfigureAwait(false);
                live.Update(0.125);
                Guid firstStep = Mark();
                float speed = live.PlayerLocomotive.CruiseControl.SelectedSpeedMpS;
                if (immediate)
                    Assert.AreEqual(0f, speed);
                else
                    Assert.IsGreaterThan(0f, speed);
                live.Update(0.125);
                live.Update(0.125);
                Assert.AreEqual(CruiseControllerPosition.Neutral, controller.ControllerPosition);
                cab.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(-90, 0));
                Assert.AreEqual(CruiseControllerPosition.ThrottleDecrease, (await controller.Snapshot().ConfigureAwait(false)).CurrentPosition);
                cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                live.Update(0.125);
                live.Update(0.125);
                live.Update(0.125);
                Guid settled = Mark();
                (string JournalPath, string BaselinePath) refused = RetainedPair(directory.FullName, "refused");
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync(recording, refused.JournalPath, refused.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(refused.BaselinePath));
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
                Assert.AreEqual(speed, (await Replay(firstStep, 1).ConfigureAwait(false)).PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                Simulation settledReplay = await Replay(settled, 2).ConfigureAwait(false);
                Assert.AreEqual(CruiseControllerPosition.Neutral, Controller(settledReplay).ControllerPosition);
                Assert.AreEqual(live.PlayerLocomotive.CruiseControl.SelectedSpeedMpS, settledReplay.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => settledReplay.Log.BranchRecoveredCommandJournalAsync(refused.JournalPath, refused.BaselinePath, Guid.NewGuid(), token)).ConfigureAwait(false);
                Assert.IsTrue(settledReplay.Log.ReplayOwnsInput);
                Assert.IsFalse(File.Exists(refused.JournalPath));

                (Simulation cutoff, _) = await CommandLog.RecoverCommandJournalAsync([root, successor], live.ClockTime - actionClock,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                await CommandJournalRecovery.AdvanceToCutoffAsync(cutoff, token).ConfigureAwait(false);
                Assert.AreEqual(actionClock, cutoff.ClockTime);
                Assert.AreEqual(SpeedRegulatorMode.Manual, cutoff.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);

                Simulation changed = await CommandLog.ReplayCommandJournalToMarkerAsync([root, successor], held, session, 2,
                    (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token).ConfigureAwait(false);
                Controller(changed).ControllerId++;
                await Assert.ThrowsExactlyAsync<InvalidDataException>(() => CommandJournalRecovery.AdvanceToMarkerAsync(changed, token)).ConfigureAwait(false);
                Assert.AreEqual(SpeedRegulatorMode.Manual, changed.PlayerLocomotive.CruiseControl.SpeedRegulatorMode);
                Assert.IsFalse(Controller(changed).StateChanged);

                File.Delete(root.JournalPath);
                File.Delete(successor.JournalPath);
                GameSaveState saved = await GameSaveFile.ReadAsync(savePath, token).ConfigureAwait(false);
                Simulation resumed = await InitializeRetainedRecoveryAsync(live, saved.ProfileSelections, token).ConfigureAwait(false);
                resumed.BeforeRestore(saved.Path, saved.InitialLocation);
                await resumed.Restore(saved.SimulatorSaveState).ConfigureAwait(false);
                resumed.PlayerLocomotive = (MSTSLocomotive)resumed.Trains[saved.ViewerSaveState.PlayerTrainIndex].Cars[saved.ViewerSaveState.PlayerLocomotiveIndex];
                Assert.AreEqual(!immediate, (await Controller(resumed).Snapshot().ConfigureAwait(false)).CheckNeutral);
                resumed.Update(0.125);
                Assert.AreEqual(speed, resumed.PlayerLocomotive.CruiseControl.SelectedSpeedMpS);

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