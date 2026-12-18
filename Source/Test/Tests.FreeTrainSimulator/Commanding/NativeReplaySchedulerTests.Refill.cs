using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Orts.ActivityRunner.Viewer3D;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.Formats.Msts.Models;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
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
        public async Task JournalDieselRefillReplaysFromRouteTileWithoutViewerAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(JournalDieselRefillReplaysFromRouteTileWithoutViewerAsync), [], TestContext).ConfigureAwait(false))
                return;

            CancellationToken token = TestContext.CancellationToken;
            DirectoryInfo directory = Directory.CreateTempSubdirectory("fts-diesel-pickup-");
            (string JournalPath, string BaselinePath) root = RetainedPair(directory.FullName, "0001");
            (string JournalPath, string BaselinePath) preHold = RetainedPair(directory.FullName, "0002");
            (string JournalPath, string BaselinePath) rejected = RetainedPair(directory.FullName, "0003");
            CommandJournalRecording recording = null;
            try
            {
                Simulation live = await CreateExploreAsync(false, false, false, directory.FullName, TractionSwitchDevice.None,
                    false, false, 3, null, "IntakePoint ( 0 10 FuelDiesel )").ConfigureAwait(false);
                MSTSDieselLocomotive diesel = (MSTSDieselLocomotive)live.PlayerLocomotive;
                Assert.HasCount(1, diesel.IntakePointList);
                const float initialFuel = 0.007f;
                diesel.FuelController.SetValue(initialFuel);
                Assert.AreNotEqual(initialFuel, diesel.DieselLevelL / diesel.MaxDieselLevelL);
                WorldPosition position = diesel.WorldPosition;
                WorldLocation location = position.WorldLocation;
                string worldFolder = Directory.CreateDirectory(live.RouteFolder.WorldFolder).FullName;
                string worldPath = Path.Combine(worldFolder, TileHelper.WorldFileName(position.Tile));
                string pickupText = FormattableString.Invariant($"""
                    Pickup ( UiD ( 57 ) Position ( {location.Location.X:R} {location.Location.Y:R} {location.Location.Z:R} )
                        QDirection ( 0 0 0 1 ) PickupType ( 7 0 ) SpeedRange ( 0 100 ) PickupCapacity ( 10000 45 ) )
                    """);
                await WriteTileAsync(pickupText).ConfigureAwait(false);
                Orts.Formats.Msts.Files.WorldFile parsed = new Orts.Formats.Msts.Files.WorldFile(worldPath);
                PickupObject pickup = Assert.IsInstanceOfType<PickupObject>(parsed.Objects[0]);
                MSTSLocomotiveViewer locomotiveViewer = CreateRefillViewer(live, out Viewer viewer);
                List<WorldFile> worldFiles = [CreatePickupTile(position.Tile, pickup)];
                SetRefillScenery(viewer, worldFiles);
                live.Log.SetReplayRefillPickupResolver(request => MSTSLocomotiveViewer.ResolveRefillPickup(worldFiles, request));

                recording = await live.Log.StartRecoverableCommandJournalRecordingAsync(root.JournalPath, root.BaselinePath,
                    Guid.NewGuid(), Guid.NewGuid(), StartupSelections(live), token).ConfigureAwait(false);
                live.Update(0.125);
                recording = await live.Log.HandoffCommandJournalRecordingAsync(recording, preHold.JournalPath, preHold.BaselinePath, token).ConfigureAwait(false);
                Guid held = Guid.NewGuid();
                Guid released = Guid.NewGuid();
                locomotiveViewer.AttemptToRefillOrUnload();
                Assert.AreEqual(1f, diesel.FuelController.UpdateValue);
                Assert.IsTrue(recording.RecordingActive);
                live.Update(0.125);
                (float Current, float Intermediate, float Update) heldState = ReadFuel(live);
                Assert.IsGreaterThan(initialFuel, heldState.Current);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(held));
                await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => live.Log.HandoffCommandJournalRecordingAsync( recording, rejected.JournalPath, rejected.BaselinePath, token)).ConfigureAwait(false);
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsFalse(File.Exists(rejected.JournalPath));
                MSTSLocomotiveViewer replacementViewer = CreateRefillViewer(live, out Viewer replacement);
                SetRefillScenery(replacement, worldFiles);
                replacementViewer.AttemptToRefillOrUnload();
                Assert.AreEqual(heldState, ReadFuel(live));
                Assert.IsTrue(recording.RecordingActive);
                Assert.IsTrue(live.Log.IsActiveRefillPickup(pickup.UiD, position.Tile));
                Assert.IsFalse(live.Log.IsActiveRefillPickup(pickup.UiD, new Tile(position.Tile.X + 1, position.Tile.Z)));
                replacementViewer.StopRefillingOrUnloading();
                replacementViewer.StopRefillingOrUnloading();
                Assert.AreEqual(0f, diesel.FuelController.UpdateValue);
                live.Update(0.125);
                (float Current, float Intermediate, float Update) releasedState = ReadFuel(live);
                Assert.IsTrue(live.Log.CaptureJournalSaveMarker(released));
                Assert.IsTrue((await recording.StopAsync().ConfigureAwait(false)).CompletedCleanly);
                recording = null;

                for (int segment = 1; segment <= 2; segment++)
                {
                    Simulation playback = await RestoreMarkerAsync(held, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    Assert.AreEqual(heldState, ReadFuel(playback));
                    playback.Log.TakeOverReplay();
                    Assert.AreEqual(0f, ReadFuel(playback).Update);
                    Assert.IsFalse(MSTSWagon.RefillProcess.OkToRefill);

                    playback = await RestoreMarkerAsync(released, segment).ConfigureAwait(false);
                    await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false);
                    Assert.AreEqual(releasedState, ReadFuel(playback));
                }

                foreach (string changedTile in new[] { string.Empty, pickupText + "\n" + pickupText, pickupText.Replace("10000 45", "10000 46", StringComparison.Ordinal) })
                {
                    await WriteTileAsync(changedTile).ConfigureAwait(false);
                    Simulation playback = await RestoreMarkerAsync(held, 2).ConfigureAwait(false);
                    await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await CommandJournalRecovery.AdvanceToMarkerAsync(playback, token).ConfigureAwait(false)).ConfigureAwait(false);
                    Assert.AreEqual(0f, ReadFuel(playback).Update);
                }

                await WriteTileAsync(pickupText).ConfigureAwait(false);
                Simulation malformedOverlay = await RestoreMarkerAsync(held, 2).ConfigureAwait(false);
                string overlayFolder = Directory.CreateDirectory(Path.Combine(worldFolder, "Openrails")).FullName;
                await File.WriteAllTextAsync(Path.Combine(overlayFolder, Path.GetFileName(worldPath)), "INVALID@@@@@@@@@JINX0w0t______\n\nTr_Worldfile ( )", token).ConfigureAwait(false);
                await Assert.ThrowsExactlyAsync<InvalidDataException>(async () => await CommandJournalRecovery.AdvanceToMarkerAsync(malformedOverlay, token).ConfigureAwait(false)).ConfigureAwait(false);
                Assert.AreEqual(0f, ReadFuel(malformedOverlay).Update);

                Task WriteTileAsync(string contents) => File.WriteAllTextAsync(worldPath,
                    "SIMISA@@@@@@@@@@JINX0w0t______\n\nTr_Worldfile (\n" + contents + "\n)", token);

                Task<Simulation> RestoreMarkerAsync(Guid marker, int segment) => CommandLog.ReplayCommandJournalToMarkerAsync(
                    [root, preHold], marker, null, segment, (selections, ct) => InitializeRetainedRecoveryAsync(live, selections, ct), token);
            }
            finally
            {
                if (recording != null)
                    await recording.StopAsync().ConfigureAwait(false);
                directory.Delete(recursive: true);
            }

            static (float Current, float Intermediate, float Update) ReadFuel(Simulation simulator)
            {
                MSTSDieselLocomotive diesel = (MSTSDieselLocomotive)simulator.PlayerLocomotive;
                return (diesel.FuelController.CurrentValue, diesel.FuelController.IntermediateValue, diesel.FuelController.UpdateValue);
            }
        }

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