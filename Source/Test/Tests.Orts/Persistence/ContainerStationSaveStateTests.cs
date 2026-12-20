using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.SaveState;

using MemoryPack;

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Xna.Framework;

using Orts.Formats.Msts.Models;
using Orts.Simulation.World;

namespace Tests.Orts.Persistence
{
    [TestClass]
    public sealed class ContainerStationSaveStateTests
    {
        private static readonly string[] ExpectedStackOrder = ["bottom", "top"];

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task PopulatedLastStackRoundTripsAndReplacesInventoryAsync(bool preloaded)
        {
            const int trackItemId = 71;
            ContainerManager source = new ContainerManager(null);
            ContainerHandlingStation original = CreateStation(source, trackItemId);
            original.StackLocations[1].Containers = new ContainerStack();
            Container bottom = await AddContainerAsync(source, original, 2, "bottom").ConfigureAwait(false);
            Container top = await AddContainerAsync(source, original, 2, "top").ConfigureAwait(false);
            Matrix reversedPose = Matrix.CreateRotationY(MathHelper.Pi);
            reversedPose.Translation = top.WorldPosition.XNAMatrix.Translation;
            top.SetWorldPosition(new WorldPosition(top.WorldPosition.Tile, reversedPose));

            SimulatorSaveState snapshot = new SimulatorSaveState { ContainerStations = await source.CaptureStationsAsync().ConfigureAwait(false) };
            original.StackLocations[2].Containers.Clear();

            byte[] bytes = MemoryPackSerializer.Serialize(snapshot);
            SimulatorSaveState decoded = MemoryPackSerializer.Deserialize<SimulatorSaveState>(bytes);
            Assert.AreSequenceEqual(bytes, MemoryPackSerializer.Serialize(decoded));
            Assert.IsTrue(decoded.ContainerStations[trackItemId].ContainerStacks[0].Containers.IsDefault);
            Assert.IsFalse(decoded.ContainerStations[trackItemId].ContainerStacks[1].Containers.IsDefault);

            ContainerManager target = new ContainerManager(null);
            ContainerHandlingStation station = CreateStation(target, trackItemId);
            Container other = new Container(station, 0); // Has a station back-reference but is not part of its inventory.
            target.Containers.Add(other);
            Container preload = preloaded ? await AddContainerAsync(target, station, 0, "preload").ConfigureAwait(false) : null;
            await target.RestoreStationsAsync(decoded.ContainerStations).ConfigureAwait(false);
            Container firstRestore = station.Containers[0];
            await target.RestoreStationsAsync(decoded.ContainerStations).ConfigureAwait(false);

            Assert.IsNull(station.StackLocations[0].Containers);
            Assert.IsEmpty(station.StackLocations[1].Containers);
            Assert.AreSequenceEqual(ExpectedStackOrder, station.StackLocations[2].Containers.Select(container => container.Name));
            Assert.AreEqual(2, station.Containers.Count);
            Assert.AreSame(station.StackLocations[2].Containers[0], station.Containers[0]);
            Assert.AreSame(station.StackLocations[2].Containers[1], station.Containers[1]);
            Assert.AreEqual(3, target.Containers.Count);
            Assert.AreSame(other, target.Containers[0]);
            Assert.AreSame(station.Containers[0], target.Containers[1]);
            Assert.AreSame(station.Containers[1], target.Containers[2]);
            Assert.IsFalse(target.Containers.Contains(firstRestore));
            Assert.IsFalse(target.Containers.Contains(preload));
            Assert.AreSame(bottom, source.Containers[0]);
            Assert.AreEqual("shape-folder", station.Containers[0].BaseShapeFileFolderSlash);
            Assert.AreEqual("cargo.load-or", station.Containers[0].LoadFilePath);
            Assert.AreEqual(station.Containers[0].HeightM, station.Containers[1].WorldPosition.Location.Y - station.Containers[0].WorldPosition.Location.Y, 0.001f);
            Assert.AreEqual(reversedPose, station.Containers[1].WorldPosition.XNAMatrix);
        }

        [TestMethod]
        public async Task InvalidStationLayoutDoesNotRemovePreloadedInventoryAsync()
        {
            ContainerManager manager = new ContainerManager(null);
            ContainerHandlingStation station = CreateStation(manager, 71);
            Container preload = await AddContainerAsync(manager, station, 0, "preload").ConfigureAwait(false);

            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => station.Restore(new ContainerStationSaveState { ContainerStacks = [] }).AsTask()).ConfigureAwait(false);

            Assert.AreSame(preload, manager.Containers.Single());
            Assert.AreSame(preload, station.Containers.Single());
            Assert.AreSame(preload, station.StackLocations[0].Containers.Single());
        }

        private static ContainerHandlingStation CreateStation(ContainerManager manager, int trackItemId)
        {
            PickupObject pickup = (PickupObject)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject));
            PickupObject.StackLocation location = (PickupObject.StackLocation)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject.StackLocation));
            typeof(PickupObject.StackLocation).GetProperty(nameof(location.Length)).SetValue(location, Container.Length20ftM);
            typeof(PickupObject.StackLocation).GetProperty(nameof(location.MaxStackedContainers)).SetValue(location, 2);
            PickupObject.StackLocationItems stacks = (PickupObject.StackLocationItems)RuntimeHelpers.GetUninitializedObject(typeof(PickupObject.StackLocationItems));
            typeof(PickupObject.StackLocationItems).GetProperty(nameof(stacks.Locations)).SetValue(stacks, new[] { location, location, location });
            typeof(PickupObject).GetProperty(nameof(pickup.StackLocations)).SetValue(pickup, stacks);
            typeof(PickupObject).GetProperty(nameof(pickup.StackLocationsLength)).SetValue(pickup, Container.Length20ftM);
            ContainerHandlingStation station = new ContainerHandlingStation(manager, new WorldPosition(default, Matrix.Identity), new FuelPickupItem(default(WorldLocation)), pickup);
            manager.ContainerStations.Add(trackItemId, station);
            return station;
        }

        private static async Task<Container> AddContainerAsync(ContainerManager manager, ContainerHandlingStation station, int stackIndex, string name)
        {
            ContainerStackLocation location = station.StackLocations[stackIndex];
            location.Containers ??= new ContainerStack();
            Container container = new Container(station, stackIndex);
            await container.Restore(new ContainerSaveState
            {
                Name = name,
                ContainerType = ContainerType.C20ft,
                ShapeFileFolder = "shape-folder",
                LoadFilePath = "cargo.load-or",
            }).ConfigureAwait(false);
            location.Containers.Add(container);
            station.Containers.Add(container);
            manager.Containers.Add(container);
            return container;
        }
    }
}