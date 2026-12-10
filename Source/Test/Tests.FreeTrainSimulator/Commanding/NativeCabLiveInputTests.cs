using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Online.Operations;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Logging;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.RollingStocks.SubSystems.PowerSupplies;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task PantographReplayPreservesInFlightCheckpointAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(PantographReplayPreservesInFlightCheckpointAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            Pantograph pantograph = locomotive.Pantographs[1];
            PantographSaveState initial = new PantographSaveState { PantographState = PantographState.Down, Delay = 2 };
            await pantograph.Restore(initial).ConfigureAwait(false);
            double origin = simulator.ClockTime;
            CommandLog log = simulator.Log;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-pantograph-replay-");
            string pathA = Path.Combine(directory.FullName, "panto-A.replay");
            string pathB = Path.Combine(directory.FullName, "panto-B.replay");
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                TriggerKey(viewer, UserCommand.ControlPantograph1, KeyEventType.KeyPressed);
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                simulator.Update(0.5);
                double clockA = simulator.ClockTime;
                TrainCarSaveState snapshot = await locomotive.Snapshot().ConfigureAwait(false);
                TrainCarSaveState restored = MemoryPackSerializer.Deserialize<TrainCarSaveState>(MemoryPackSerializer.Serialize(snapshot));
                PantographSaveState checkpoint = restored.WagonSaveState.PantographSaveStates[0];
                Assert.AreEqual(PantographState.Raising, checkpoint.PantographState);
                Assert.AreEqual(0.5, checkpoint.Time, 1e-8);
                Assert.AreEqual(2.0, checkpoint.Delay, 1e-8);
                await log.CaptureReplaySave(pathA, clockA).PublishAsync(token).ConfigureAwait(false);

                simulator.Update(0.5);
                CabViewDiscreteRenderer selector = CreateCabPointerControl(viewer, CabViewControlType.Pantograph, CabViewControlStyle.OnOff, out _);
                selector.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                Assert.AreEqual(PantographState.Lowering, pantograph.State);
                simulator.Update(0.25);
                double clockB = simulator.ClockTime;
                await AssertLoweringAsync().ConfigureAwait(false);
                await log.CaptureReplaySave(pathB, clockB).PublishAsync(token).ConfigureAwait(false);

                simulator.ClockTime = origin;
                await pantograph.Restore(initial).ConfigureAwait(false);
                await log.LoadLogAsync(pathB, clockB, token).ConfigureAwait(false);
                log.PrepareManualReplay(0);
                ReplayEntry<PantographRequest> raise = Assert.IsInstanceOfType<ReplayEntry<PantographRequest>>(simulator.ReplayCommandList[0]);
                Assert.AreEqual(1, raise.Payload.Number);
                Assert.IsTrue(raise.Payload.Raised);
                log.BeginReplay(false, 0);
                simulator.Update(clockA - origin);
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                Assert.AreEqual(0.5, (await pantograph.Snapshot().ConfigureAwait(false)).Time, 1e-8);
                simulator.Update(clockB - clockA);
                Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                await AssertLoweringAsync().ConfigureAwait(false);

                simulator.ClockTime = clockA;
                await locomotive.Restore(restored).ConfigureAwait(false);
                Assert.HasCount(restored.WagonSaveState.PantographSaveStates.Count, locomotive.Pantographs);
                pantograph = locomotive.Pantographs[1];
                Assert.AreEqual(PantographState.Raising, pantograph.State);
                Assert.AreEqual(0.5, (await pantograph.Snapshot().ConfigureAwait(false)).Time, 1e-8);
                await log.LoadLogAsync(pathB, clockB, token).ConfigureAwait(false);
                int index = log.FindReplayCheckpoint(marker => marker.FileStem == "panto-A");
                Assert.IsGreaterThanOrEqualTo(0, index);
                log.PrepareManualReplay(index + 1);
                Assert.HasCount(2, simulator.ReplayCommandList);
                ReplayEntry<PantographRequest> lower = Assert.IsInstanceOfType<ReplayEntry<PantographRequest>>(simulator.ReplayCommandList[0]);
                Assert.AreEqual(1, lower.Payload.Number);
                Assert.IsFalse(lower.Payload.Raised);
                log.BeginReplay(false, 0);
                simulator.Update(clockB - clockA);
                Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
                await AssertLoweringAsync().ConfigureAwait(false);
            }
            finally
            {
                locomotiveViewer.UnregisterUserCommandHandling();
                File.Delete(pathA);
                File.Delete(pathB);
                directory.Delete();
            }

            async Task AssertLoweringAsync()
            {
                PantographSaveState state = await pantograph.Snapshot().ConfigureAwait(false);
                Assert.AreEqual(PantographState.Lowering, state.PantographState);
                Assert.AreEqual(0.75, state.Time, 1e-8);
                Assert.AreEqual(PantographState.Down, locomotive.Pantographs[2].State);
            }
        }

        [TestMethod]
        public async Task MirrorsAndCabRadioStayLiveWithoutChangingReplayOrJournalAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(MirrorsAndCabRadioStayLiveWithoutChangingReplayOrJournalAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            CabViewDiscreteRenderer mirrors = CreateCabPointerControl(viewer, CabViewControlType.Orts_Mirros, CabViewControlStyle.OnOff, out _);
            CabViewDiscreteRenderer radio = CreateCabPointerControl(viewer, CabViewControlType.Cab_Radio, CabViewControlStyle.OnOff, out _);
            List<TrainEvent> soundEvents = new List<TrainEvent>();
            locomotive.OnCarSound += (_, args) => soundEvents.Add(args.SoundEvent);
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-presentation-controls-");
            string journalPath = Path.Combine(directory.FullName, "controls.journal");
            string replayPath = Path.Combine(directory.FullName, "controls.replay");
            Guid baseline = Guid.NewGuid();
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                simulator.GamePaused = true;
                CommandJournalRecording recording = await simulator.Log.StartCommandJournalRecordingAsync(journalPath, Guid.NewGuid(), baseline, TestContext.CancellationToken).ConfigureAwait(false);
                CommandJournalDrainResult drain;
                try
                {
                    simulator.Update(0);
                    simulator.GamePaused = false;
                    ToggleByKeyboard();
                    Assert.IsTrue(locomotive.MirrorOpen);
                    Assert.IsTrue(locomotive.CabRadioOn);
                    Assert.IsEmpty(simulator.Log.CommandList);
                    locomotive.SetTrainBrakeValue(0.35f);
                    simulator.Update(0.125);
                }
                finally
                {
                    drain = await recording.StopAsync().ConfigureAwait(false);
                }

                Assert.IsTrue(drain.CompletedCleanly);
                Assert.AreEqual(0, drain.UnacknowledgedInputCount);
                await simulator.Log.CaptureReplaySave(replayPath, simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                CommandLog saved = new CommandLog(null);
                await saved.LoadLogAsync(replayPath, simulator.ClockTime, TestContext.CancellationToken).ConfigureAwait(false);
                Assert.HasCount(2, saved.CommandList);
                Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(saved.CommandList[0]);
                Assert.IsInstanceOfType<ReplaySaveMarker>(saved.CommandList[1]);

                IReplayEntry suffix = BeginQueuedReplay(simulator);
                int commandCount = simulator.Log.CommandList.Count;
                mirrors.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                radio.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                Assert.IsFalse(locomotive.MirrorOpen);
                Assert.IsFalse(locomotive.CabRadioOn);
                ToggleByKeyboard();
                Assert.IsTrue(locomotive.MirrorOpen);
                Assert.IsTrue(locomotive.CabRadioOn);
                Assert.IsTrue(simulator.Log.ReplayActive);
                Assert.AreSame(suffix, simulator.ReplayCommandList[0]);
                Assert.HasCount(commandCount, simulator.Log.CommandList);
                Assert.AreSequenceEqual(new[] { TrainEvent.MirrorOpen, TrainEvent.CabRadioOn, TrainEvent.MirrorClose, TrainEvent.CabRadioOff, TrainEvent.MirrorOpen, TrainEvent.CabRadioOn }, soundEvents.FindAll(sound => sound is TrainEvent.MirrorOpen or TrainEvent.MirrorClose or TrainEvent.CabRadioOn or TrainEvent.CabRadioOff));

                Simulation recovered = await CreateExploreAsync().ConfigureAwait(false);
                Assert.IsFalse(await JournalOperation<Func<string, Guid, CancellationToken, Task<bool>>>(recovered.Log, "LoadBrakeJournalAsync")(journalPath, baseline, TestContext.CancellationToken).ConfigureAwait(false));
                Func<bool> beginBatch = JournalOperation<Func<bool>>(recovered.Log, "BeginNextBrakeJournalBatch");
                Assert.IsTrue(beginBatch());
                do
                {
                    recovered.Update(0.125);
                } while (beginBatch());
                Assert.AreEqual(0.35f, recovered.PlayerLocomotive.TrainBrakeController.CurrentValue, 0.001f);
                Assert.IsFalse(recovered.PlayerLocomotive.MirrorOpen);
                Assert.IsFalse(recovered.PlayerLocomotive.CabRadioOn);
            }
            finally
            {
                locomotiveViewer.UnregisterUserCommandHandling();
                File.Delete(journalPath);
                File.Delete(replayPath);
                directory.Delete();
            }

            ToggleByKeyboard();
            Assert.IsTrue(locomotive.MirrorOpen, "Unregistering the locomotive must remove its mirror binding.");
            Assert.IsTrue(locomotive.CabRadioOn, "Unregistering the locomotive must remove its cab radio binding.");

            void ToggleByKeyboard()
            {
                TriggerKey(viewer, UserCommand.ControlMirror, KeyEventType.KeyPressed);
                TriggerKey(viewer, UserCommand.ControlCabRadio, KeyEventType.KeyPressed);
            }
        }

        [TestMethod]
        public async Task CabBrakeDragStopsDeferredReplayBeforeSettingLiveValueAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabBrakeDragStopsDeferredReplayBeforeSettingLiveValueAsync), Array.Empty<object>(), TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            locomotive.SetTrainBrakeValue(0.2f);
            simulator.ReplayCommandList.Add(new ReplayEntry<TrainBrakeAdjustment>(simulator.ClockTime, new TrainBrakeAdjustment(true, 2)));
            simulator.Log.CommandList.Clear();
            simulator.Log.BeginReplay(false, 0);
            simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.IsFalse(simulator.Log.ReplayActive);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);

            Viewer viewer = (Viewer)RuntimeHelpers.GetUninitializedObject(typeof(Viewer));
            typeof(Viewer).GetProperty(nameof(Viewer.Simulator)).SetValue(viewer, simulator);
            CabViewDiscreteRenderer brake = CreateCabPointerControl(viewer, CabViewControlType.Train_Brake, CabViewControlStyle.Not_Sprung, out _);
            float before = locomotive.TrainBrakeController.IntermediateValue;
            int commandCount = simulator.Log.CommandList.Count;
            Vector2 drag = new Vector2(before < 0.5f ? 30 : -30, 0);
            brake.HandleUserInput(GenericButtonEventType.None, Point.Zero, drag);
            brake.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            brake.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
            Assert.IsTrue(simulator.Log.ReplayOwnsInput);
            Assert.AreEqual(before, locomotive.TrainBrakeController.IntermediateValue);
            Assert.HasCount(commandCount, simulator.Log.CommandList);

            brake.HandleUserInput(GenericButtonEventType.Down, Point.Zero, drag);
            TrainBrakeCaptureState after = await CaptureBrakeAsync(locomotive).ConfigureAwait(false);
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.AreEqual(ContinuousInteractionEndReason.ReplayTakeover, after.Completed.Header.EndReason);
            Assert.AreEqual(before, after.Completed.Motion.IntermediateValue, 1e-6f, "Takeover must capture the old handle position, not the live setter's result.");
            Assert.AreEqual(before + drag.X / 100, after.Current.Motion.IntermediateValue, 1e-6f);
            Assert.AreEqual(0f, after.Current.Motion.Direction);
            Assert.HasCount(commandCount + 1, simulator.Log.CommandList);
            Assert.IsInstanceOfType<ReplayEntry<TrainBrakeValue>>(simulator.Log.CommandList[^1]);
        }

        private static readonly string[] value = new[] { "default" };

        [TestMethod]
        [DataRow(30, 25)]
        [DataRow(50, 5)]
        [DataRow(-50, -5)]
        public async Task CabDisplayAndSubThresholdReverserDragPreserveQueuedReplayAsync(int initialPixels, int additionalPixels)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabDisplayAndSubThresholdReverserDragPreserveQueuedReplayAsync), new object[] { initialPixels, additionalPixels }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            simulator.SetCommandReceivers();
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            IReplayEntry suffix = BeginQueuedReplay(simulator);
            CabViewDiscreteRenderer gauge = CreateCabPointerControl(viewer, CabViewControlType.Speedometer, CabViewControlStyle.Pressed, out _);
            gauge.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            Assert.IsTrue(simulator.Log.ReplayActive);

            CabRenderer cab = (CabRenderer)RuntimeHelpers.GetUninitializedObject(typeof(CabRenderer));
            typeof(CabRenderer).GetProperty(nameof(CabRenderer.ActiveScreen)).SetValue(cab, value);
            typeof(MSTSLocomotiveViewer).GetProperty(nameof(MSTSLocomotiveViewer.CabRenderer)).SetValue(locomotiveViewer, cab);
            typeof(Viewer).GetField("playerLocomotiveViewer", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(viewer, locomotiveViewer);
            CabViewDiscreteRenderer screen = CreateCabPointerControl(viewer, CabViewControlType.Orts_Screen_Select, CabViewControlStyle.Pressed, out CabViewDiscreteControl control);
            typeof(CabViewDiscreteControl).GetProperty(nameof(CabViewDiscreteControl.NewScreens)).SetValue(control, new Collection<CabViewScreenData> { new CabViewScreenData("status", -1) });
            int commandCount = simulator.Log.CommandList.Count;
            screen.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            Assert.AreEqual("status", cab.ActiveScreen[0]);
            screen.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
            Assert.AreEqual("status", cab.ActiveScreen[0]);
            Assert.HasCount(commandCount, simulator.Log.CommandList);
            Assert.IsTrue(simulator.Log.ReplayActive);

            CabViewDiscreteRenderer reverser = CreateCabPointerControl(viewer, CabViewControlType.Direction, CabViewControlStyle.None, out _);
            reverser.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(initialPixels, 0));
            Assert.IsTrue(simulator.Log.ReplayActive, "Travel up to and including half a notch must not issue a command.");
            Assert.AreSame(suffix, simulator.ReplayCommandList[0]);
            Assert.HasCount(commandCount, simulator.Log.CommandList);
            reverser.HandleUserInput(GenericButtonEventType.Down, Point.Zero, new Vector2(additionalPixels, 0));
            Assert.IsFalse(simulator.Log.ReplayActive, "Two successive drags must accumulate across the threshold exactly once.");
            Assert.IsEmpty(simulator.ReplayCommandList);
            Assert.HasCount(commandCount + 1, simulator.Log.CommandList);
            Assert.IsInstanceOfType<ReverserCommand>(simulator.Log.CommandList[^1]);
        }

        private static CabViewDiscreteRenderer CreateCabPointerControl(Viewer viewer, CabViewControlType type, CabViewControlStyle style, out CabViewDiscreteControl control)
        {
            // Only texture loading needs a graphics device. Supply the same input fields read by the 2D and 3D cab handlers.
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            control = (CabViewDiscreteControl)RuntimeHelpers.GetUninitializedObject(typeof(CabViewDiscreteControl));
            typeof(CabViewControl).GetProperty(nameof(CabViewControl.ControlType)).SetValue(control, new ControlType(type, 0));
            typeof(CabViewControl).GetProperty(nameof(CabViewControl.ControlStyle)).SetValue(control, style);
            typeof(CabViewControl).GetField("_bounds", fields).SetValue(control, new Rectangle(0, 0, 100, 100));
            CabViewDiscreteRenderer renderer = (CabViewDiscreteRenderer)RuntimeHelpers.GetUninitializedObject(typeof(CabViewDiscreteRenderer));
            typeof(CabViewControlRenderer).GetField("viewer", fields).SetValue(renderer, viewer);
            typeof(CabViewControlRenderer).GetField("locomotive", fields).SetValue(renderer, viewer.Simulator.PlayerLocomotive);
            typeof(CabViewControlRenderer).GetField("control", fields).SetValue(renderer, control);
            typeof(CabViewDiscreteRenderer).GetField("ControlDiscrete", fields).SetValue(renderer, control);
            return renderer;
        }
    }
}