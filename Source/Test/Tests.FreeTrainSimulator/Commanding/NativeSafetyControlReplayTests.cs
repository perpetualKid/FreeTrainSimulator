using System;
using System.IO;
using System.Linq;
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
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        public async Task SafetyControlsReplayFromOriginWithoutReleasingEmergencyOnTakeoverAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(SafetyControlsReplayFromOriginWithoutReleasingEmergencyOnTakeoverAsync), [], TestContext).ConfigureAwait(false))
                return;

            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-safety-replay-");
            try
            {
                Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
                MSTSLocomotiveViewer cabViewer = CreateRefillViewer(simulator, out Viewer viewer);
                cabViewer.RegisterUserCommandHandling();
                try
                {
                    CommandLog log = simulator.Log;
                    MSTSLocomotive locomotive = simulator.PlayerLocomotive;
                    CabViewDiscreteRenderer reset = CreateCabPointerControl(viewer, CabViewControlType.Reset, CabViewControlStyle.While_Pressed, out _);
                    CabViewDiscreteRenderer emergency = CreateCabPointerControl(viewer, CabViewControlType.Emergency_Brake, CabViewControlStyle.OnOff, out _);
                    string path = Path.Combine(directory.FullName, "manual" + FileNameExtensions.ReplayFile);
                    double origin = simulator.ClockTime;
                    TriggerKey(viewer, UserCommand.ControlEmergencyPushButton, KeyEventType.KeyPressed);
                    Assert.IsTrue(locomotive.EmergencyButtonPressed);
                    Assert.IsTrue(locomotive.TrainBrakeController.EmergencyBrakingPushButton);
                    simulator.Update(0.125);
                    TrainCarSaveState latchedSnapshot = await locomotive.Snapshot().ConfigureAwait(false);
                    byte[] latchedBytes = MemoryPackSerializer.Serialize(latchedSnapshot);
                    await log.CaptureReplaySave(Path.Combine(directory.FullName, "latched" + FileNameExtensions.ReplayFile), simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    TriggerKey(viewer, UserCommand.ControlAlerter, KeyEventType.KeyPressed);
                    Assert.IsTrue(locomotive.TrainControlSystem.AlerterButtonPressed);
                    Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(path, simulator.ClockTime));
                    simulator.Update(0.125);
                    TriggerKey(viewer, UserCommand.ControlAlerter, KeyEventType.KeyReleased);
                    Assert.IsFalse(locomotive.TrainControlSystem.AlerterButtonPressed);
                    reset.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    Assert.IsTrue(locomotive.TrainControlSystem.AlerterButtonPressed);
                    reset.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(locomotive.TrainControlSystem.AlerterButtonPressed);
                    emergency.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                    Assert.IsFalse(locomotive.TrainBrakeController.EmergencyBrakingPushButton);
                    simulator.Update(0.125);
                    await log.CaptureReplaySave(path, simulator.ClockTime).PublishAsync(TestContext.CancellationToken).ConfigureAwait(false);
                    await log.LoadReplayHistoryAsync(path, simulator.ClockTime, TestContext.CancellationToken).ConfigureAwait(false);

                    Assert.AreEqual(-1, log.FindReplayCheckpoint(_ => true));
                    Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(1));
                    ReplayEntry<SafetyControlRequest>[] entries = log.ReplayHistory.OfType<ReplayEntry<SafetyControlRequest>>().ToArray();
                    Assert.AreSequenceEqual(new bool?[] { true, true, false, true, false, false }, entries.Select(entry => entry.Payload.Pressed).ToArray());
                    Assert.AreSequenceEqual(new[] { origin, origin + 0.125, origin + 0.25, origin + 0.25, origin + 0.25, origin + 0.25 }, entries.Select(entry => entry.ClockTime).ToArray());

                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Update(0.375).Status);
                    Assert.IsFalse(locomotive.TrainControlSystem.AlerterButtonPressed);
                    Assert.IsFalse(locomotive.EmergencyButtonPressed);
                    Assert.IsFalse(locomotive.TrainBrakeController.EmergencyBrakingPushButton);

                    await locomotive.Restore(MemoryPackSerializer.Deserialize<TrainCarSaveState>(latchedBytes)).ConfigureAwait(false);
                    Assert.IsTrue(locomotive.EmergencyButtonPressed);
                    Assert.IsTrue(locomotive.TrainBrakeController.EmergencyBrakingPushButton);
                    TriggerKey(viewer, UserCommand.ControlEmergencyPushButton, KeyEventType.KeyPressed);
                    Assert.IsFalse(locomotive.EmergencyButtonPressed);
                    Assert.IsFalse(locomotive.TrainBrakeController.EmergencyBrakingPushButton);

                    await log.LoadReplayHistoryAsync(path, origin + 0.375, TestContext.CancellationToken).ConfigureAwait(false);
                    simulator.ClockTime = origin;
                    log.PrepareManualReplay(0);
                    log.BeginReplay(false, 0);
                    simulator.Update(0.125);
                    Assert.IsTrue(locomotive.TrainControlSystem.AlerterButtonPressed);
                    Assert.IsTrue(locomotive.EmergencyButtonPressed);
                    log.TakeOverReplay();
                    Assert.IsFalse(locomotive.TrainControlSystem.AlerterButtonPressed);
                    Assert.IsTrue(locomotive.EmergencyButtonPressed);
                    Assert.IsTrue(locomotive.TrainBrakeController.EmergencyBrakingPushButton);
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
    }
}