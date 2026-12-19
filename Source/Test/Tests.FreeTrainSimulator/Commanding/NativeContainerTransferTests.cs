using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.SaveState;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.World;

using Tests.FreeTrainSimulator.Simulator;

using Simulation = Orts.Simulation.Simulator;

namespace Tests.FreeTrainSimulator.Commanding
{
    public sealed partial class NativeReplaySchedulerTests
    {
        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task ContainerTransferTakesOverOnlyAfterFindingCompatibleStackAsync(bool unload)
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(ContainerTransferTakesOverOnlyAfterFindingCompatibleStackAsync), new object[] { unload }, TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSWagon wagon = simulator.PlayerLocomotive;
            ContainerHandlingStation station = CreateContainerStation();
            Container container = unload ? new Container(wagon, "wagon.load-or") : new Container(station, 0);
            FreightAnimations freight;
            using (MemoryStream stream = new MemoryStream(Encoding.ASCII.GetBytes("( )")))
            using (STFReader reader = new STFReader(stream, "container.wag", Encoding.ASCII, false))
            {
                freight = new FreightAnimations(reader, wagon);
            }
            typeof(TrainCar).GetProperty(nameof(TrainCar.FreightAnimations)).SetValue(wagon, freight);
            FreightAnimationDiscrete animation = new FreightAnimationDiscrete(freight, unload ? container : null, LoadPosition.Center, Vector3.Zero, Container.Length20ftM);
            if (!unload)
            {
                station.Containers.Add(container);
                typeof(ContainerStackLocation).GetProperty(nameof(ContainerStackLocation.Containers)).SetValue(station.StackLocations[0], new ContainerStack { container });
            }
            else
            {
                station.StackLocations[0].Usable = false;
            }

            IReplayEntry suffix = BeginQueuedReplay(simulator);
            void AssertIdle()
            {
                Assert.AreEqual(ContainerStationStatus.Idle, station.Status);
                Assert.IsFalse(ContainerHandlingStation.ActiveOperations);
                Assert.IsFalse(station.Movement[VectorDirection.Y]);
                Assert.IsFalse(station.MoveGrabber);
                Assert.IsNull(typeof(ContainerHandlingStation).GetField("LinkedFreightAnimation", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(station));
                Assert.AreEqual(PickupType.None, freight.FreightType);
                Assert.IsFalse(wagon.UnloadingPartsOpen);
                Assert.IsTrue(simulator.Log.ReplayOwnsInput);
                Assert.AreSame(suffix, simulator.PendingReplayEntries[0]);
            }
            Assert.IsFalse(wagon.TryStartContainerTransfer(station, animation, unload, () => Assert.Fail("Rejected transfer took over replay.")));
            AssertIdle();

            if (unload)
                station.StackLocations[0].Usable = true;
            else
                animation = new FreightAnimationDiscrete(freight, null, LoadPosition.Center, Vector3.Zero, Container.Length40ftM);
            Assert.IsTrue(wagon.TryStartContainerTransfer(station, animation, unload, () =>
            {
                AssertIdle();
                simulator.Log.TakeOverReplay();
            }));
            Assert.IsFalse(simulator.Log.ReplayOwnsInput);
            Assert.IsEmpty(simulator.PendingReplayEntries);
            Assert.AreEqual(unload ? ContainerStationStatus.UnloadRaiseToPick : ContainerStationStatus.LoadRaiseToPick, station.Status);
            Assert.IsTrue(ContainerHandlingStation.ActiveOperations);
            Assert.IsTrue(station.Movement[VectorDirection.Y]);
            Assert.AreEqual(PickupType.Container, freight.FreightType);
            Assert.AreEqual(unload, wagon.UnloadingPartsOpen);
            Assert.IsFalse(wagon.TryStartContainerTransfer(station, animation, unload, () => Assert.Fail("Busy station accepted another transfer.")));
            simulator.ContainerManager.ContainerStations.Add(71, station);
            await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => simulator.Snapshot().AsTask()).ConfigureAwait(false);
        }

        [TestMethod]
        public async Task EmptyFreightSlotRestoreDoesNotRegisterContainerAsync()
        {
            if (await NativeTestIsolation.InvokeAsync(typeof(NativeReplaySchedulerTests), nameof(EmptyFreightSlotRestoreDoesNotRegisterContainerAsync), [], TestContext).ConfigureAwait(false))
                return;

            Simulation simulator = await CreateExploreAsync().ConfigureAwait(false);
            MSTSWagon wagon = simulator.PlayerLocomotive;
            FreightAnimations freight;
            using (MemoryStream stream = new MemoryStream(Encoding.ASCII.GetBytes("( )")))
            using (STFReader reader = new STFReader(stream, "container.wag", Encoding.ASCII, false))
            {
                freight = new FreightAnimations(reader, wagon);
            }
            FreightAnimationDiscrete slot = new FreightAnimationDiscrete(freight);
            int inventoryCount = simulator.ContainerManager.Containers.Count;

            await slot.Restore(new FreightAnimationSaveState { PickupType = PickupType.Container }).ConfigureAwait(false);

            Assert.IsNull(slot.Container);
            Assert.AreEqual(inventoryCount, simulator.ContainerManager.Containers.Count);
        }

        private static ContainerHandlingStation CreateContainerStation()
        {
            PickupObject pickup = (PickupObject)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject));
            PickupObject.StackLocation location = (PickupObject.StackLocation)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject.StackLocation));
            typeof(PickupObject.StackLocation).GetProperty(nameof(location.Length)).SetValue(location, Container.Length40ftM);
            typeof(PickupObject.StackLocation).GetProperty(nameof(location.MaxStackedContainers)).SetValue(location, 1);
            PickupObject.StackLocationItems stacks = (PickupObject.StackLocationItems)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject.StackLocationItems));
            typeof(PickupObject.StackLocationItems).GetProperty(nameof(stacks.Locations)).SetValue(stacks, new[] { location });
            typeof(PickupObject).GetProperty(nameof(pickup.StackLocations)).SetValue(pickup, stacks);
            typeof(PickupObject).GetProperty(nameof(pickup.StackLocationsLength)).SetValue(pickup, Container.Length40ftM);
            typeof(PickupObject).GetProperty(nameof(pickup.MaxStackedContainers)).SetValue(pickup, 1);
            typeof(PickupObject).GetProperty(nameof(pickup.GrabberArmsParts)).SetValue(pickup, 2);
            return new ContainerHandlingStation(default, new FuelPickupItem(default(WorldLocation)), pickup);
        }
    }
}