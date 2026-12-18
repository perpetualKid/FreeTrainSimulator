using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Scripting.Api;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks.SubSystems.ControlSystems;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task IndexedTcsControlsReplayNativeCallbacksAndReleaseOnlyButtonsAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(IndexedTcsControlsReplayNativeCallbacksAndReleaseOnlyButtonsAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-tcs-replay-");
            try
            {
                Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
                MSTSLocomotiveViewer cabViewer = CreateRefillViewer(simulator, out Viewer viewer);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    ScriptedTrainControlSystem tcs = simulator.PlayerLocomotive.TrainControlSystem;
                    IndexedTcsTestScript script = new IndexedTcsTestScript();
                    typeof(ScriptedTrainControlSystem).GetField("script", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tcs, script);
                    CabViewDiscreteRenderer cab = CreateCabPointerControl(viewer, CabViewControlType.Orts_TCS, CabViewControlStyle.While_Pressed, out CabViewDiscreteControl control);
                    typeof(CabViewControl).GetProperty(nameof(CabViewControl.ControlType)).SetValue(control, new ControlType("ORTS_TCS7"));
                    CabViewDiscreteRenderer latched = CreateCabPointerControl(viewer, CabViewControlType.Orts_TCS, CabViewControlStyle.OnOff, out CabViewDiscreteControl latchControl);
                    typeof(CabViewControl).GetProperty(nameof(CabViewControl.ControlType)).SetValue(latchControl, new ControlType("ORTS_TCS8"));
                    string path = Path.Combine(directory.FullName, "manual" + FileNameExtensions.ReplayFile);
                    double origin = simulator.ClockTime;

                    TriggerKey(viewer, UserCommand.ControlTCSGeneric1, KeyEventType.KeyPressed);
                    cab.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    latched.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    latched.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    simulator.Update(0.125);
                    TriggerKey(viewer, UserCommand.ControlTCSGeneric1, KeyEventType.KeyReleased);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    TriggerKey(viewer, UserCommand.ControlTCSGeneric2, KeyEventType.KeyReleased);
                    simulator.Update(0.125);
                    (TCSEvent, string)[] expected =
                    [
                        (TCSEvent.GenericTCSButtonPressed, "0"), (TCSEvent.GenericTCSSwitchOn, "0"),
                        (TCSEvent.GenericTCSButtonPressed, "6"), (TCSEvent.GenericTCSSwitchOn, "6"),
                        (TCSEvent.GenericTCSSwitchOn, "7"), (TCSEvent.GenericTCSButtonPressed, "7"), (TCSEvent.GenericTCSSwitchOn, "7"),
                        (TCSEvent.GenericTCSButtonReleased, "0"), (TCSEvent.GenericTCSButtonReleased, "6"),
                        (TCSEvent.GenericTCSSwitchOff, "6"), (TCSEvent.GenericTCSSwitchOff, "6"),
                        (TCSEvent.GenericTCSButtonReleased, "1"),
                    ];
                    Assert.AreSequenceEqual(expected, script.Events);
                    await log.CaptureReplaySave(path, simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, simulator.ClockTime, TestContext.CancellationToken).ConfigureAwait(false);
                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));

                    script.Events.Clear();
                    tcs.TCSCommandSwitchOn.Clear();
                    tcs.TCSCommandButtonDown.Clear();
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Update(0.25).Status);
                    Assert.AreSequenceEqual(expected, script.Events);
                    Assert.IsTrue(tcs.TCSCommandSwitchOn[0]);
                    Assert.IsFalse(tcs.TCSCommandSwitchOn[6]);
                    Assert.IsTrue(tcs.TCSCommandButtonDown[7]);

                    byte[] snapshot = MemoryPackSerializer.Serialize(await tcs.Snapshot().ConfigureAwait(false));
                    tcs.TCSCommandSwitchOn.Clear();
                    tcs.TCSCommandButtonDown.Clear();
                    script.Events.Clear();
                    await tcs.Restore(MemoryPackSerializer.Deserialize<ScriptedTrainControlSystemSaveState>(snapshot)).ConfigureAwait(false);
                    Assert.IsEmpty(script.Events);
                    Assert.IsTrue(tcs.TCSCommandButtonDown[7]);
                    TriggerKey(viewer, UserCommand.ControlTCSGeneric1, KeyEventType.KeyPressed);
                    Assert.AreEqual((TCSEvent.GenericTCSSwitchOff, "0"), script.Events[^1]);
                    TriggerKey(viewer, UserCommand.ControlTCSGeneric1, KeyEventType.KeyReleased);

                    await log.LoadReplayHistoryAsync(path, origin + 0.25, TestContext.CancellationToken).ConfigureAwait(false);
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    simulator.Update(0.0625);
                    Assert.IsTrue(tcs.TCSCommandButtonDown[0]);
                    Assert.IsTrue(tcs.TCSCommandButtonDown[6]);
                    Assert.IsTrue(tcs.TCSCommandSwitchOn[6]);
                    int takeoverStart = script.Events.Count;
                    TriggerKey(viewer, UserCommand.ControlTCSGeneric2, KeyEventType.KeyReleased);
                    Assert.AreSequenceEqual(new (TCSEvent, string)[]
                    {
                        (TCSEvent.GenericTCSButtonReleased, "0"), (TCSEvent.GenericTCSButtonReleased, "6"), (TCSEvent.GenericTCSButtonReleased, "1"),
                    }, script.Events.Skip(takeoverStart).ToArray());
                    Assert.IsFalse(tcs.TCSCommandButtonDown[0]);
                    Assert.IsFalse(tcs.TCSCommandButtonDown[6]);
                    Assert.IsTrue(tcs.TCSCommandSwitchOn[0]);
                    Assert.IsTrue(tcs.TCSCommandSwitchOn[6]);
                    Assert.IsTrue(tcs.TCSCommandButtonDown[7]);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));

                    await log.LoadReplayHistoryAsync(path, origin + 0.25, TestContext.CancellationToken).ConfigureAwait(false);
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    simulator.Update(0.0625);
                    MSTSLocomotive outgoing = simulator.PlayerLocomotive;
                    int departureStart = script.Events.Count;
                    simulator.PlayerLocomotive = null;
                    cab.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.AreSequenceEqual(new (TCSEvent, string)[]
                    {
                        (TCSEvent.GenericTCSButtonReleased, "0"), (TCSEvent.GenericTCSButtonReleased, "6"),
                    }, script.Events.Skip(departureStart).ToArray());
                    Assert.IsTrue(tcs.TCSCommandButtonDown[7]);
                    simulator.PlayerLocomotive = outgoing;
                    Assert.ThrowsExactly<InvalidDataException>(() => simulator.Update(0.125));
                }
                finally
                {
                    cabViewer.UnregisterUserCommandHandling();
                }
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private sealed class IndexedTcsTestScript : TrainControlSystem
        {
            public List<(TCSEvent, string)> Events { get; } = new List<(TCSEvent, string)>();
            protected override TrainControlSystemStateSaver StateSaver => null;

            public override void Initialize() { }
            public override void Update() { }

            public override void HandleEvent(TCSEvent evt, string message)
            {
                if (evt is TCSEvent.GenericTCSButtonPressed or TCSEvent.GenericTCSButtonReleased or TCSEvent.GenericTCSSwitchOn or TCSEvent.GenericTCSSwitchOff)
                    Events.Add((evt, message));
            }
        }
    }
}