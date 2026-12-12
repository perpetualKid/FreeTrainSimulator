using System;

using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Imported.State;

using MemoryPack;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable]
    internal sealed partial class ReplayJournalRecovery
    {
        /// <summary>Gets the committed journal boundary associated with the snapshot.</summary>
        public ReplayJournalCheckpoint Checkpoint { get; }
        /// <summary>Gets the route identity in the caller's initialized native content context.</summary>
        public string RouteHierarchy { get; }
        /// <summary>Gets the native restore path name.</summary>
        public string PathName { get; }
        /// <summary>Gets the native restore starting location.</summary>
        public WorldLocation InitialLocation { get; }
        /// <summary>Gets the simulator snapshot at the checkpoint boundary.</summary>
        public SimulatorSaveState Snapshot { get; }

        public ReplayJournalRecovery(ReplayJournalCheckpoint checkpoint, string routeHierarchy, string pathName, WorldLocation initialLocation, SimulatorSaveState snapshot)
        {
            ArgumentNullException.ThrowIfNull(checkpoint);
            ArgumentException.ThrowIfNullOrWhiteSpace(routeHierarchy);
            if (snapshot == null || snapshot.ClockTime != checkpoint.ClockTime)
                throw new ArgumentException("Recovery snapshot and checkpoint clocks do not match.");
            Checkpoint = checkpoint;
            RouteHierarchy = routeHierarchy;
            PathName = pathName;
            InitialLocation = initialLocation;
            Snapshot = snapshot;
        }
    }
}