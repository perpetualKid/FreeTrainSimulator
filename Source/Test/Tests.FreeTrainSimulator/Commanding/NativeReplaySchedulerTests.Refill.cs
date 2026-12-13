using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.Formats.Msts.Models;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;
using ViewerWorld = Orts.ActivityRunner.Viewer3D.Environment.World;
using WorldSpeedRange = Orts.Formats.Msts.Models.Range;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow("exact")]
        [DataRow("wrong-id")]
        [DataRow("headless")]
        [DataRow("takeover")]
        public async Task ContinuousRefillReplaysOnlyTheRecordedPickupAndStopsOnItsReleaseAsync(string playback)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ContinuousRefillReplaysOnlyTheRecordedPickupAndStopsOnItsReleaseAsync),
                new object[] { playback }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(simulator, out Viewer viewer);
            MSTSDieselLocomotive locomotive = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
            locomotive.IntakePointList.Add(new IntakePoint(0, 10, PickupType.FuelDiesel));
            WorldPosition position = locomotive.WorldPosition;
            PickupObject pickup = CreateDieselPickup(57, position);
            WorldFile tile = CreatePickupTile(position.Tile, pickup);
            List<WorldFile> worldFiles = new List<WorldFile> { tile };
            SetRefillScenery(viewer, worldFiles);
            simulator.Log.SetReplayRefillPickupResolver(request => MSTSLocomotiveViewer.ResolveRefillPickup(worldFiles, request));

            locomotive.FuelController.SetValue(0.4f);
            double pressClock = simulator.ClockTime;
            locomotiveViewer.AttemptToRefillOrUnload();
            Assert.AreEqual(1f, locomotive.FuelController.UpdateValue);
            ReplayEntry<RefillRequest> press = Assert.IsInstanceOfType<ReplayEntry<RefillRequest>>(simulator.Log.ReplayHistory[0]);
            Assert.AreEqual(pressClock, press.ClockTime);
            Assert.IsTrue(press.Payload.Pressed);
            Assert.AreEqual(57u, press.Payload.Pickup.ObjectId);
            Assert.AreEqual(0.4f, press.Payload.Pickup.InitialFraction);
            Assert.AreEqual(locomotive.FuelController.StepSize, press.Payload.Pickup.StepSize);
            Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("held" + FileNameExtensions.ReplayFile, pressClock));

            simulator.ClockTime += 1;
            locomotiveViewer.StopRefillingOrUnloading();
            locomotiveViewer.StopRefillingOrUnloading();
            Assert.AreEqual(0f, locomotive.FuelController.UpdateValue);
            Assert.HasCount(2, simulator.Log.ReplayHistory);
            ReplayEntry<RefillRequest> release = Assert.IsInstanceOfType<ReplayEntry<RefillRequest>>(simulator.Log.ReplayHistory[1]);
            Assert.AreEqual(pressClock + 1, release.ClockTime);
            Assert.AreEqual(press.Payload with { Pressed = false }, release.Payload);
            Assert.IsNotNull(simulator.Log.CaptureReplaySave("released" + FileNameExtensions.ReplayFile, simulator.ClockTime));

            simulator.ClockTime = pressClock;
            locomotive.FuelController.SetValue(0.4f);
            if (playback == "wrong-id")
            {
                tile.PickupList.Clear();
                tile.PickupList.Add(CreateDieselPickup(58, position));
            }
            if (playback == "headless")
                simulator.Log.SetReplayRefillPickupResolver(null);

            simulator.Log.ReplayHistory.Clear();
            simulator.PendingReplayEntries.Add(press);
            simulator.PendingReplayEntries.Add(release);
            simulator.Log.BeginReplay(false, 0);
            if (playback is "wrong-id" or "headless")
            {
                if (playback == "headless")
                    Assert.ThrowsExactly<NotSupportedException>(() => simulator.Update(0, ReplayWaitMode.Accelerated));
                else
                    Assert.ThrowsExactly<InvalidDataException>(() => simulator.Update(0, ReplayWaitMode.Accelerated));
                Assert.AreEqual(ReplayPlaybackState.Failed, simulator.Log.Status);
                Assert.AreEqual(0f, locomotive.FuelController.UpdateValue);
                Assert.HasCount(2, simulator.PendingReplayEntries);
                Assert.IsEmpty(simulator.Log.ReplayHistory);
                return;
            }

            simulator.Update(0, ReplayWaitMode.Accelerated);
            Assert.AreEqual(1f, locomotive.FuelController.UpdateValue);
            if (playback == "takeover")
            {
                simulator.Log.TakeOverReplay();
                Assert.ThrowsExactly<NotSupportedException>(() => simulator.Log.CaptureReplaySave("interrupted" + FileNameExtensions.ReplayFile, simulator.ClockTime));
            }
            else
            {
                // Release must stop the captured controller even if the pickup has left the loaded scenery.
                tile.PickupList.Clear();
                simulator.Update(1, ReplayWaitMode.Accelerated);
                Assert.AreEqual(ReplayPlaybackState.Complete, simulator.Log.Status);
                Assert.IsGreaterThan(0.4f, locomotive.FuelController.CurrentValue);
            }
            Assert.AreEqual(0f, locomotive.FuelController.UpdateValue);
        }

        private static PickupObject CreateDieselPickup(uint id, WorldPosition position)
        {
            PickupObject pickup = (PickupObject)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject));
            typeof(WorldObject).GetProperty(nameof(WorldObject.UiD)).SetValue(pickup, id);
            typeof(WorldObject).GetField("_worldPosition", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(pickup, position);
            typeof(PickupObject).GetProperty(nameof(PickupObject.PickupType)).SetValue(pickup, PickupType.FuelDiesel);
            PickupObject.CapacityData capacity = (PickupObject.CapacityData)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject.CapacityData));
            typeof(PickupObject.CapacityData).GetProperty(nameof(PickupObject.CapacityData.FeedRateKGpS)).SetValue(capacity, 20f);
            typeof(PickupObject).GetProperty(nameof(PickupObject.Capacity)).SetValue(pickup, capacity);
            WorldSpeedRange speed = (WorldSpeedRange)RuntimeHelpers.GetUninitializedObject(typeof(WorldSpeedRange));
            typeof(WorldSpeedRange).GetProperty(nameof(WorldSpeedRange.UpperLimit)).SetValue(speed, 100f);
            typeof(PickupObject).GetProperty(nameof(PickupObject.SpeedRange)).SetValue(pickup, speed);
            return pickup;
        }

        private static WorldFile CreatePickupTile(Tile position, PickupObject pickup)
        {
            WorldFile tile = (WorldFile)RuntimeHelpers.GetUninitializedObject(typeof(WorldFile));
            typeof(WorldFile).GetField("tile", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tile, position);
            typeof(WorldFile).GetField("<PickupList>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(tile, new List<PickupObject> { pickup });
            return tile;
        }

        private static void SetRefillScenery(Viewer viewer, List<WorldFile> worldFiles)
        {
            ViewerWorld world = (ViewerWorld)RuntimeHelpers.GetUninitializedObject(typeof(ViewerWorld));
            SceneryDrawer scenery = (SceneryDrawer)RuntimeHelpers.GetUninitializedObject(typeof(SceneryDrawer));
            scenery.WorldFiles = worldFiles;
            typeof(ViewerWorld).GetField("<Scenery>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(world, scenery);
            typeof(Viewer).GetProperty(nameof(Viewer.World)).SetValue(viewer, world);
        }
    }
}