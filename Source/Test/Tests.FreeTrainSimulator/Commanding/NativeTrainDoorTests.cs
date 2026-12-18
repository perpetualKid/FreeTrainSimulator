using System;
using System.IO;
using System.Threading;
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
using Orts.Simulation.RollingStocks.SubSystems;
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
        public async Task TrainDoorsReplayFromOriginAndSettledCheckpointAsync(bool splitPlaybackSteps)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(TrainDoorsReplayFromOriginAndSettledCheckpointAsync), [splitPlaybackSteps], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSLocomotive locomotive = simulator.PlayerLocomotive;
            Door left = locomotive.Doors[DoorSide.Left];
            Door right = locomotive.Doors[DoorSide.Right];
            right.OpeningDelayS = right.ClosingDelayS = 2;
            right.Initialize();
            locomotive.UsingRearCab = true;
            double origin = simulator.ClockTime;
            CommandLog log = simulator.Log;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-door-replay-");
            string pathA = Path.Combine(directory.FullName, "doors-A" + FileNameExtensions.ReplayFile);
            string pathB = Path.Combine(directory.FullName, "doors-B" + FileNameExtensions.ReplayFile);
            locomotiveViewer.RegisterUserCommandHandling();
            try
            {
                TriggerKey(viewer, UserCommand.ControlDoorLeft, KeyEventType.KeyPressed);
                Assert.AreEqual(DoorState.Opening, right.State);
                Assert.AreEqual(DoorState.Closed, left.State);
                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(pathA, origin));
                Assert.HasCount(1, log.ReplayHistory);
                byte[] movingSnapshot = MemoryPackSerializer.Serialize(await locomotive.Snapshot().ConfigureAwait(false));
                simulator.Update(3);
                Assert.AreEqual(DoorState.Open, right.State);
                double clockA = simulator.ClockTime;
                byte[] snapshot = MemoryPackSerializer.Serialize(await locomotive.Snapshot().ConfigureAwait(false));
                await log.CaptureReplaySave(pathA, clockA).PublishAsync(token).ConfigureAwait(false);

                simulator.Update(1);
                double closeClock = simulator.ClockTime;
                CabViewDiscreteRenderer selector = CreateCabPointerControl(viewer, CabViewControlType.Orts_RightDoor, CabViewControlStyle.OnOff, out _);
                selector.HandleUserInput(GenericButtonEventType.Pressed, Point.Zero, Vector2.Zero);
                selector.HandleUserInput(GenericButtonEventType.Released, Point.Zero, Vector2.Zero);
                Assert.AreEqual(DoorState.Closing, right.State);
                Assert.ThrowsExactly<NotSupportedException>(() => log.CaptureReplaySave(pathB, closeClock));
                Assert.HasCount(3, log.ReplayHistory);
                simulator.Update(3);
                Assert.AreEqual(DoorState.Closed, right.State);
                double openLeftClock = simulator.ClockTime;
                TriggerKey(viewer, UserCommand.ControlDoorRight, KeyEventType.KeyPressed);
                Assert.AreEqual(DoorState.Opening, left.State);
                simulator.Update(0.25);
                Assert.AreEqual(DoorState.Open, left.State);
                double clockB = simulator.ClockTime;
                await log.CaptureReplaySave(pathB, clockB).PublishAsync(token).ConfigureAwait(false);

                // Replay uses the resolved train side, not the cab orientation at playback time.
                locomotive.UsingRearCab = false;
                left.SetDoor(false);
                simulator.Update(0);
                simulator.ClockTime = origin;
                await log.LoadReplayHistoryAsync(pathB, clockB, token).ConfigureAwait(false);
                log.PrepareManualReplay(0);
                ReplayEntry<TrainDoorRequest> open = Assert.IsInstanceOfType<ReplayEntry<TrainDoorRequest>>(simulator.PendingReplayEntries[0]);
                Assert.AreEqual(DoorSide.Right, open.Payload.Side);
                Assert.IsTrue(open.Payload.Open);
                log.BeginReplay(false, 0);
                simulator.Update(0);
                Assert.AreEqual(DoorState.Opening, right.State);
                AdvancePlayback(clockA - origin);
                Assert.AreEqual(DoorState.Open, right.State);
                Assert.AreEqual(DoorState.Closed, left.State);
                AssertSuffix(closeClock - clockA, openLeftClock - closeClock);

                simulator.ClockTime = clockA;
                await log.LoadReplayHistoryAsync(pathB, clockB, token).ConfigureAwait(false);
                int checkpoint = log.FindReplayCheckpoint(marker => marker.FileStem == "doors-A");
                Assert.IsGreaterThanOrEqualTo(0, checkpoint);
                // Older histories could point at a snapshot saved with a door in motion.
                await locomotive.Restore(MemoryPackSerializer.Deserialize<TrainCarSaveState>(movingSnapshot)).ConfigureAwait(false);
                Assert.AreEqual(DoorState.Opening, right.State);
                InvalidDataException failure = Assert.ThrowsExactly<InvalidDataException>(() => log.PrepareManualReplay(checkpoint + 1));
                Assert.Contains("moving player train doors", failure.Message);
                await locomotive.Restore(MemoryPackSerializer.Deserialize<TrainCarSaveState>(snapshot)).ConfigureAwait(false);
                Assert.AreEqual(DoorState.Open, right.State);
                Assert.AreEqual(DoorState.Closed, left.State);
                log.PrepareManualReplay(checkpoint + 1);
                Assert.HasCount(3, simulator.PendingReplayEntries);
                log.BeginReplay(false, 0);
                AssertSuffix(closeClock - clockA, openLeftClock - closeClock);
            }
            finally
            {
                locomotiveViewer.UnregisterUserCommandHandling();
                directory.Delete(recursive: true);
            }

            void AssertSuffix(double untilClose, double untilOpenLeft)
            {
                simulator.Update(untilClose);
                Assert.AreEqual(DoorState.Closing, right.State);
                AdvancePlayback(untilOpenLeft);
                Assert.AreEqual(DoorState.Closed, right.State);
                Assert.AreEqual(DoorState.Opening, left.State);
                simulator.Update(0.25);
                Assert.AreEqual(DoorState.Open, left.State);
                Assert.AreEqual(ReplayPlaybackState.Complete, log.Status);
            }

            void AdvancePlayback(double elapsed)
            {
                if (splitPlaybackSteps)
                {
                    simulator.Update(0.25);
                    elapsed -= 0.25;
                }
                simulator.Update(elapsed);
            }
        }
    }
}