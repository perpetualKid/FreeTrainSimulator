// COPYRIGHT 2012, 2013 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

// This file is the responsibility of the 3D & Environment Team.

using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.SaveState;

using Orts.Formats.Msts.Models;
using Orts.Formats.OpenRails.Files;

namespace Orts.Simulation.World
{
    public class ContainerManager
    {
        private readonly object registrationLock = new object();

        internal Simulator Simulator { get; }
        internal int ActiveOperations { get; set; }
        internal LoadStationsPopulationFile LoadStationsPopulationFile { get; private set; }
        public Dictionary<int, ContainerHandlingStation> ContainerStations { get; } = new Dictionary<int, ContainerHandlingStation>();
        public Collection<Container> Containers { get; } = new Collection<Container>();
        public Dictionary<string, Container> LoadedContainers { get; } = new Dictionary<string, Container>();

        public ContainerManager(Simulator simulator)
        {
            Simulator = simulator;
        }

        public void LoadPopulationFromFile(string fileName)
        {
            LoadStationsPopulationFile = new LoadStationsPopulationFile(fileName);
        }

        public ContainerHandlingStation CreateContainerStation(WorldPosition shapePosition, int trackItemId, PickupObject pickupObject)
        {
            FuelPickupItem trackItem = Simulator.FuelManager.FuelPickupItems[trackItemId];
            return new ContainerHandlingStation(this, shapePosition, trackItem, pickupObject);
        }

        internal void RegisterStation(WorldPosition shapePosition, int trackItemId, PickupObject pickupObject)
        {
            // World-file discovery is parallel and station construction can also preload shared inventory.
            lock (registrationLock)
                ContainerStations.Add(trackItemId, CreateContainerStation(shapePosition, trackItemId, pickupObject));
        }

        internal void RegisterRestoredWagonContainer(Container container)
        {
            lock (registrationLock)
                Containers.Add(container);
        }

        internal async ValueTask<SaveStateMap<int, ContainerStationSaveState>> CaptureStationsAsync()
        {
            Dictionary<int, ContainerStationSaveState> snapshots = new Dictionary<int, ContainerStationSaveState>(ContainerStations.Count);
            foreach ((int trackItemId, ContainerHandlingStation station) in ContainerStations.OrderBy(entry => entry.Key))
                snapshots.Add(trackItemId, await station.Snapshot().ConfigureAwait(false));
            return SaveStateMap<int, ContainerStationSaveState>.Capture(snapshots);
        }

        internal async ValueTask RestoreStationsAsync(SaveStateMap<int, ContainerStationSaveState> snapshots)
        {
            if (snapshots == null || snapshots.Count != ContainerStations.Count)
                throw new InvalidDataException("The saved container stations do not match the route.");
            foreach ((int trackItemId, ContainerHandlingStation station) in ContainerStations)
            {
                if (!snapshots.TryGetValue(trackItemId, out ContainerStationSaveState snapshot) || snapshot == null)
                    throw new InvalidDataException("The saved container stations do not match the route.");
                station.ValidateRestore(snapshot);
            }
            foreach ((int trackItemId, ContainerStationSaveState snapshot) in snapshots)
                await ContainerStations[trackItemId].RestoreInventoryAsync(snapshot).ConfigureAwait(false);
        }

        public void Update()
        {
            foreach (ContainerHandlingStation containerStation in ContainerStations.Values)
                containerStation.Update();
        }
    }
}

