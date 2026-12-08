using System;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Online.Operations;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Logging;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task CabBrakeDragStopsDeferredReplayBeforeSettingLiveValueAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabBrakeDragStopsDeferredReplayBeforeSettingLiveValueAsync), Array.Empty<object>(), TestContext, true).ConfigureAwait(false))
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
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(CabDisplayAndSubThresholdReverserDragPreserveQueuedReplayAsync), new object[] { initialPixels, additionalPixels }, TestContext, true).ConfigureAwait(false))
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
            SelectScreenCommand.Receiver = viewer;
            CabViewDiscreteRenderer screen = CreateCabPointerControl(viewer, CabViewControlType.Orts_Screen_Select, CabViewControlStyle.Pressed, out CabViewDiscreteControl control);
            typeof(CabViewDiscreteControl).GetProperty(nameof(CabViewDiscreteControl.NewScreens)).SetValue(control, new Collection<CabViewScreenData> { new CabViewScreenData("status", 0) });
            screen.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
            Assert.AreEqual("status", cab.ActiveScreen[0]);
            Assert.IsTrue(simulator.Log.ReplayActive);

            CabViewDiscreteRenderer reverser = CreateCabPointerControl(viewer, CabViewControlType.Direction, CabViewControlStyle.None, out _);
            int commandCount = simulator.Log.CommandList.Count;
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