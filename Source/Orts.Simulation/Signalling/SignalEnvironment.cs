// COPYRIGHT 2013 by the Open Rails project.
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

// This module covers all classes and code for signal, speed post, track occupation and track reservation control

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Snapshots;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Signalling;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.Track;

namespace Orts.Simulation.Signalling
{

    /// <summary>
    /// Class Signals
    /// </summary>
    public class SignalEnvironment : ISaveStateApi<SignalEnvironmentSaveState>
    {
        private const double SignalPlacementTolerance = 2.5;

        /// Gets an array of all the SignalObjects.
        public List<Signal> Signals { get; private set; }

        private readonly TrackDatabase trackDatabase;
        internal bool UsesScriptedSignals { get; }

        public SignalConfigurationModel SignalConfig { get; }

        public int OrtsSignalTypeCount { get; private set; }

        private int updateStart;
        private readonly int updateStep;

        public List<PlatformDetails> PlatformDetailsList { get; } = new List<PlatformDetails>();
        public Dictionary<int, int> PlatformXRefList { get; } = new Dictionary<int, int>();
        public Dictionary<string, List<int>> StationXRefList { get; } = new Dictionary<string, List<int>>();

        public bool UseLocationPassingPaths { get; private set; }   // Use location-based style processing of passing paths (set by Simulator)
        internal Dictionary<int, DeadlockInfo> DeadlockInfoList;    // each deadlock info has unique reference

        internal Dictionary<int, int> DeadlockReference;            // cross-reference between trackcircuitsection (key) and deadlockinforeference (value)

        /// <summary>
        /// Runtime-computed cross-references from track node index to track circuit sections.
        /// Populated during <see cref="CreateTrackCircuits"/> and used by consumers that previously
        /// accessed <c>TrackNode.TrackCircuitCrossReferences</c> through the legacy TrackDB.
        /// </summary>
        internal Dictionary<int, TrackCircuitCrossReferences> NodeCrossReferences { get; } = new Dictionary<int, TrackCircuitCrossReferences>();

        /// <summary>
        /// Returns the primary <see cref="TrackCircuitSection"/> associated with the given track node index,
        /// or <see langword="null"/> if no cross-reference exists.
        /// </summary>
        public TrackCircuitSection GetJunctionSection(int nodeIndex)
        {
            if (NodeCrossReferences.TryGetValue(nodeIndex, out TrackCircuitCrossReferences crossReferences) && crossReferences != null && crossReferences.Count > 0)
            {
                int sectionIndex = crossReferences[0]?.Index ?? -1;
                if ((uint)sectionIndex < (uint)TrackCircuitSection.TrackCircuitList.Count)
                    return TrackCircuitSection.TrackCircuitList[sectionIndex];
            }

            return null;
        }

        private List<Milepost> milepostList = new List<Milepost>();                     // list of mileposts
        private int foundMileposts;

        /// <summary>
        /// Migration bridge: maps track-item ID (tdbRef) to signal/milepost index.
        /// Parallels the mutable <c>SignalItem.SignalObject</c> / <c>SpeedPostItem.SignalObject</c>
        /// property writes. During validation both paths are populated; read sites compare them.
        /// Once confirmed clean, the mutable property writes will be removed.
        /// </summary>
        internal Dictionary<int, int> TrackItemSignalIndex { get; } = new Dictionary<int, int>();

        /// <summary>
        /// Constructor
        /// </summary>
        public SignalEnvironment(bool locationPassingPaths, CancellationToken token)
        {
            UseLocationPassingPaths = locationPassingPaths;
            Dictionary<int, int> platformList = new Dictionary<int, int>();

            trackDatabase = RuntimeDataResolver.Instance.TrackWorld.TrackDatabase;

            SignalConfig = RuntimeDataResolver.Instance.SignalConfiguration;

            // Restore signal type registry from the pre-built configuration model
            SignalTypeRegistry registry = SignalTypeRegistry.Restore(SignalConfig);
            OrtsSignalTypeCount = registry.FunctionCount;

            // read SIGSCR files

            Trace.Write(" SIGSCR ");
            string scriptPath = SignalConfig.Tags.TryGetValue("ScriptFilesPath", out string path) ? path : Path.GetDirectoryName(Simulator.Instance.RouteFolder.SignalConfigurationFile);
            SignalScriptProcessing.Initialize(new SignalScripts(scriptPath, SignalConfig.ScriptFiles, SignalConfig.SignalTypes, registry));

            ConcurrentBag<SignalWorldInfo> signalWorldList = new ConcurrentBag<SignalWorldInfo>();
            ConcurrentDictionary<int, SignalWorldInfo> signalWorldLookup = new ConcurrentDictionary<int, SignalWorldInfo>();
            ConcurrentDictionary<int, uint> platformSidesList = new ConcurrentDictionary<int, uint>();
            ConcurrentDictionary<int, int> speedPostWorldLookup = new ConcurrentDictionary<int, int>();
            ConcurrentDictionary<int, SpeedpostWorldInfo> speedPostWorldList = new ConcurrentDictionary<int, SpeedpostWorldInfo>();

            // build list of signal world file information
            BuildSignalWorld(Simulator.Instance.RouteFolder.WorldFolder, SignalConfig, signalWorldList, signalWorldLookup, speedPostWorldList, speedPostWorldLookup, platformSidesList, token);

            // build list of signals in TDB file
            BuildSignalList(platformList, signalWorldList);

            if (Signals.Count > 0)
            {
                // Add CFG info

                AddSignalConfiguration(SignalConfig);

                // Add World info
                AddWorldInfo(signalWorldLookup, speedPostWorldLookup, speedPostWorldList);

                InitializeSignals();

                // check for any backfacing heads in signals
                // if found, split signal
                SplitBackfacing();
                //                Signals.RemoveAll(signal => signal == null);
            }

            SetNumSignalHeads();

            //
            // Create trackcircuit database
            //
            CreateTrackCircuits();

            //
            // Process platform information
            //

            ProcessPlatforms(platformList, platformSidesList);

            //
            // Process tunnel information
            //

            ProcessTunnels();

            //
            // Process trough information
            //

            ProcessTroughs();

            //Signals.RemoveAll(signal => signal.SignalHeads.Count <= 0);
            //Signals.RemoveAll(signal => !signal.ValidateSignal());
            //Signals.RemoveAll(signal => signal == null);
            //re-index the elements
            for (int i = 0; i < Signals.Count; i++)
            {
                Signals[i].ResetIndex(i);
            }

            // Migration validation: verify dictionary population after final re-indexing
            Trace.TraceInformation($"[Migration] TrackItemSignalIndex populated with {TrackItemSignalIndex.Count} entries " +
                $"across {Signals.Count} signals (note: milepost entries are included but foundMileposts " +
                $"is already cleaned up by CreateTrackCircuits).");

            updateStep = (Signals.Count / 20) + 1;
            UsesScriptedSignals = Signals.Exists(signal => signal.HasJournalUnsupportedScript);

            DeadlockInfoList = new Dictionary<int, DeadlockInfo>();
            DeadlockReference = new Dictionary<int, int>();
        }

        /// <summary>
        /// Restore Train links
        /// Train links must be restored separately as Trains is restored later as Signals
        /// </summary>
        public void RestoreTrains(List<Train> trains) => RestoreTrains(trains, default, true);

        internal void RestoreTrains(List<Train> trains, ImmutableArray<Direction?> signalOwnerDirections, bool recalculateAspects)
        {
            ArgumentNullException.ThrowIfNull(trains);

            foreach (TrackCircuitSection section in TrackCircuitSection.TrackCircuitList)
            {
                section.CircuitState.RestoreTrains(trains, section.Index);
            }

            //TODO 20201103 could those loops be combined? need to check for dependencies/cross references
            // restore train information       
            if (Signals != null)
            {
                for (int i = 0; i < Signals.Count; i++)
                {
                    Signals[i].RestoreTrains(trains, signalOwnerDirections.IsDefault ? null : signalOwnerDirections[i]);
                }

                // restore correct aspects
                if (recalculateAspects)
                    foreach (Signal signal in Signals)
                        signal.RestoreAspect();
            }
        }

        internal JournalSignalCheckpoint CaptureJournalSignalCheckpoint() => Signals.Count == 0 || UsesScriptedSignals ? null : new JournalSignalCheckpoint
        {
            TopologyDigest = JournalSignalTopology.Capture(this).ToImmutableArray(),
            OwnerDirections = Signals.Select(signal => signal.EnabledTrain?.Direction).ToImmutableArray(),
            RuntimeStates = Signals.Select(signal => signal.CaptureJournalRuntimeState()).ToImmutableArray(),
            UpdateCursor = updateStart,
        };

        internal void RestoreJournalSignalState(ImmutableArray<JournalSignalRuntimeState> states, int cursor)
        {
            if (cursor < 0 || cursor >= Math.Max(1, Signals.Count) || states.Length != Signals.Count)
                throw new InvalidDataException("Journal signal runtime state does not match the signal update cursor.");
            for (int i = 0; i < Signals.Count; i++)
                Signals[i].RestoreJournalRuntimeState(states[i]);
            updateStart = cursor;
        }

        public async ValueTask<SignalEnvironmentSaveState> Snapshot()
        {
            return new SignalEnvironmentSaveState()
            {
                Signals = Signals?.Count > 0 ? await Signals.SnapshotImmutableArray<SignalSaveState, Signal>().ConfigureAwait(false) : default,
                TrackCircuitSectionsCount = TrackCircuitSection.TrackCircuitList?.Count ?? -1,
                TrackCircuitSections = TrackCircuitSection.TrackCircuitList?.Count > 0 ? await TrackCircuitSection.TrackCircuitList.SnapshotImmutableArray<TrackCircuitSectionSaveState, TrackCircuitSection>().ConfigureAwait(false) : default,
                LocationPassingPathsEnabled = UseLocationPassingPaths,
                DeadlockReferences = SaveStateMap<int, int>.Capture(DeadlockReference),
                GlobalDeadlockIndex = DeadlockInfo.GlobalDeadlockIndex,
                DeadlockDetails = SaveStateMap<int, DeadlockInfoSaveState>.Capture(await DeadlockInfoList.SnapshotDictionary<DeadlockInfoSaveState, DeadlockInfo, int>().ConfigureAwait(false)),
            };
        }

        internal static ImmutableArray<ImmutableArray<Direction>> CaptureJournalOccupationDirections(SignalEnvironmentSaveState snapshot)
        {
            List<TrackCircuitSection> sections = TrackCircuitSection.TrackCircuitList;
            if (sections.Count != (snapshot.TrackCircuitSections.IsDefault ? 0 : snapshot.TrackCircuitSections.Length))
                throw new InvalidOperationException("Track circuits changed while capturing the journal baseline.");

            ImmutableArray<ImmutableArray<Direction>>.Builder result = ImmutableArray.CreateBuilder<ImmutableArray<Direction>>(sections.Count);
            for (int i = 0; i < sections.Count; i++)
            {
                TrackCircuitSectionSaveState section = snapshot.TrackCircuitSections[i];
                if (sections[i].Index != section.Index)
                    throw new InvalidOperationException("Track circuit order changed while capturing the journal baseline.");
                result.Add(sections[i].CircuitState.CaptureJournalOccupationDirections(section.TrackCircuitState));
            }
            return result.MoveToImmutable();
        }

        public ValueTask Restore(SignalEnvironmentSaveState saveState) => Restore(saveState, default);

        internal async ValueTask Restore(SignalEnvironmentSaveState saveState, ImmutableArray<ImmutableArray<Direction>> occupationDirections)
        {
            ArgumentNullException.ThrowIfNull(saveState, nameof(saveState));

            List<TrackCircuitSection> sections = TrackCircuitSection.TrackCircuitList;
            ValidateRestoreTopology(saveState, sections);

            if (Signals.Count > 0)
                await Signals.RestoreCollectionOnExistingInstances(saveState.Signals).ConfigureAwait(false);

            if (sections.Count > 0)
            {
                if (occupationDirections.IsDefault)
                    await sections.RestoreCollectionOnExistingInstances(saveState.TrackCircuitSections).ConfigureAwait(false);
                else
                    for (int i = 0; i < sections.Count; i++)
                        await sections[i].Restore(saveState.TrackCircuitSections[i], occupationDirections[i]).ConfigureAwait(false);
            }
            UseLocationPassingPaths = saveState.LocationPassingPathsEnabled;
            DeadlockReference = saveState.DeadlockReferences.ToDictionary();
            DeadlockInfo.GlobalDeadlockIndex = saveState.GlobalDeadlockIndex;

            await DeadlockInfoList.RestoreDictionaryCreateNewInstances(saveState.DeadlockDetails?.ToDictionary()).ConfigureAwait(false);
        }

        private void ValidateRestoreTopology(SignalEnvironmentSaveState saveState, List<TrackCircuitSection> sections)
        {
            if (sections.Count != (saveState.TrackCircuitSections.IsDefault ? 0 : saveState.TrackCircuitSections.Length))
                throw new SavedRouteTopologyMismatchException("Cannot resume route due to altered data: TrackCircuits do not match.");
            if (Signals == null || Signals.Count != (saveState.Signals.IsDefault ? 0 : saveState.Signals.Length))
                throw new SavedRouteTopologyMismatchException("Cannot resume route due to altered data: Signals do not match.");

            for (int i = 0; i < Signals.Count; i++)
            {
                SignalSaveState signal = saveState.Signals[i];
                if (signal == null)
                    throw new InvalidDataException($"Cannot resume route: saved signal {i} is missing.");
                if (Signals[i].Index != signal.SignalIndex)
                    throw new SavedRouteTopologyMismatchException("Cannot resume route due to altered data: Signal order does not match.");
            }

            for (int i = 0; i < sections.Count; i++)
            {
                TrackCircuitSection section = sections[i];
                TrackCircuitSectionSaveState savedSection = saveState.TrackCircuitSections[i];
                if (savedSection == null)
                    throw new InvalidDataException($"Cannot resume route: saved TrackCircuit {i} is missing.");
                if (section.Index != savedSection.Index)
                    throw new SavedRouteTopologyMismatchException("Cannot resume route due to altered data: TrackCircuit order does not match.");

                TrackCircuitPinMatrix activePins = savedSection.ActivePins;
                if (activePins == null || activePins.DirectionCount != 2 || activePins.LocationCount != 2)
                    throw new InvalidDataException($"Cannot resume route: saved TrackCircuit {section.Index} has invalid pin dimensions.");

                // An inactive pin describes switch alignment, not the underlying graph.
                for (int direction = 0; direction < activePins.DirectionCount; direction++)
                    for (int location = 0; location < activePins.LocationCount; location++)
                    {
                        TrackCircuitPinSaveState savedPin = activePins[direction, location];
                        TrackPin routePin = section.Pins[(TrackDirection)direction, (SignalLocation)location];
                        if (savedPin.Link >= 0 && (savedPin.Link != routePin.Link || savedPin.Direction != routePin.Direction))
                            throw new SavedRouteTopologyMismatchException($"Cannot resume route due to altered data: TrackCircuit {section.Index} links do not match.");
                    }
            }
        }

        /// <summary>
        /// Read all world files to get signal flags
        /// </summary>
        private void BuildSignalWorld(string worldPath, SignalConfigurationModel sigcfg, ConcurrentBag<SignalWorldInfo> signalWorldList,
            ConcurrentDictionary<int, SignalWorldInfo> signalWorldLookup, ConcurrentDictionary<int, SpeedpostWorldInfo> speedpostWorldList, ConcurrentDictionary<int, int> speedpostLookup, ConcurrentDictionary<int, uint> platformSidesList, CancellationToken token)
        {
            HashSet<TokenID> Tokens = new HashSet<TokenID>
            {
                TokenID.Signal,
                TokenID.Speedpost,
                TokenID.Platform,
                TokenID.Pickup,
            };

            int speedPostIndex = 0;

            Parallel.ForEach(Directory.EnumerateFiles(worldPath, "w-??????+??????.w"), new ParallelOptions() { MaxDegreeOfParallelism = System.Environment.ProcessorCount, CancellationToken = token },
                (fileName) =>
                {
                    try
                    {

                        WorldFile worldFile = new WorldFile(fileName, Tokens);
                        // loop through all signals
                        bool extendedWFileRead = false;
                        foreach (WorldObject worldObject in worldFile.Objects)
                        {
                            if (worldObject is SignalObject signalObject && signalObject.SignalUnits != null)//SignalUnits may be null if this has no unit, will ignore it and treat it as static in scenary.cs
                            {
                                //check if signalheads are on same or adjacent tile as signal itself - otherwise there is an invalid match
                                bool invalid = false;
                                foreach (SignalUnit signalUnit in signalObject.SignalUnits)
                                {
                                    Tile delta = trackDatabase.TrackItems[signalUnit.TrackItem].Location.Tile - worldObject.WorldPosition.Tile;
                                    if (signalUnit.TrackItem >= trackDatabase.TrackItems.Length || Math.Abs(delta.X) > 1 || Math.Abs(delta.Z) > 1)
                                    {
                                        Trace.TraceWarning($"Signal referenced in .w file {worldObject.WorldPosition.Tile} as TrItem {signalUnit.TrackItem} not present in .tdb file ");
                                        invalid = true;
                                        break;
                                    }
                                }
                                if (invalid)
                                    continue;

                                // if valid, add signal
                                SignalWorldInfo signalWorldInfo = new SignalWorldInfo(signalObject, sigcfg);
                                signalWorldList.Add(signalWorldInfo);
                                foreach (KeyValuePair<int, int> reference in signalWorldInfo.HeadReference)
                                {
                                    if (!signalWorldLookup.TryAdd(reference.Key, signalWorldInfo))
                                        Trace.TraceWarning($"Key {reference.Key} already exists for SignalWorldInfo");
                                }
                            }
                            else if (worldObject is SpeedPostObject speedPostObj)
                            {
                                int index = Interlocked.Increment(ref speedPostIndex);
                                speedpostWorldList.TryAdd(index, new SpeedpostWorldInfo(speedPostObj));
                                foreach (int trItemId in speedPostObj.TrackItemIds.TrackDbItems)
                                {
                                    speedpostLookup.TryAdd(trItemId, index);
                                }
                            }
                            else if (worldObject is PlatformObject platformObject)
                            {
                                platformSidesList.TryAdd(platformObject.TrackItemIds.TrackDbItems[0], platformObject.PlatformData);
                                platformSidesList.TryAdd(platformObject.TrackItemIds.TrackDbItems[1], platformObject.PlatformData);
                            }
                            else if (worldObject is PickupObject pickupObject && pickupObject.PickupType == PickupType.Container)
                            {
                                if (!extendedWFileRead)
                                {
                                    string orWorldFile = Path.Combine(worldPath, FolderStructure.OpenRailsSpecificFolder, Path.GetFileName(fileName));
                                    if (File.Exists(orWorldFile))
                                    {
                                        // We have an OR-specific addition to world file
                                        worldFile.InsertORSpecificData(orWorldFile, Tokens);
                                        extendedWFileRead = true;
                                    }
                                }
                                Simulator.Instance.ContainerManager.RegisterStation(worldObject.WorldPosition, pickupObject.TrackItemIds.TrackDbItems[0], pickupObject);

                                //if (worldObject.QDirection != null && worldObject.Position != null)
                                //{
                                //    var MSTSPosition = worldObject.Position;
                                //    var MSTSQuaternion = worldObject.QDirection;
                                //    var XNAQuaternion = new Quaternion((float)MSTSQuaternion.A, (float)MSTSQuaternion.B, -(float)MSTSQuaternion.C, (float)MSTSQuaternion.D);
                                //    var XNAPosition = new Vector3((float)MSTSPosition.X, (float)MSTSPosition.Y, -(float)MSTSPosition.Z);
                                //    var worldMatrix = new WorldPosition(worldFile.TileX, worldFile.TileZ, XNAPosition, XNAQuaternion);
                                //    var containerStation = Simulator.ContainerManager.CreateContainerStation(worldMatrix, from tid in pickupObject.TrackItemIds.TrackDbItems where tid.db == 0 select tid.dbID, pickupObject);
                                //    Simulator.Instance.ContainerManager.ContainerHandlingItems.Add(pickupObject.TrackItemIds.TrackDbItems[0], containerStation);
                                //}
                                //else
                                //{
                                //    Trace.TraceWarning($"Container station {worldObject.UiD} within .w file {worldFile.TileX} {worldFile.TileZ} is missing Matrix3x3 and QDirection");
                                //}
                            }
                        }
                    }
                    catch (FileLoadException error)
                    {
                        Trace.WriteLine(error);
                    }
                });
            Trace.TraceInformation("Loading WorldFiles for Signal World");
        }

        /// <summary>
        /// Update : perform signal updates
        /// </summary>
        public void Update(bool fullUpdate)
        {
            //TODO 20201125 re-enable Parallelism 
            if (fullUpdate)
            {
                for (int i = 0; i < Signals.Count; i++)
                {
                    Signals[i].Update();
                }
                //Parallel.ForEach(Signals, new ParallelOptions() { MaxDegreeOfParallelism = System.Environment.ProcessorCount }, (signal) =>
                //{
                //    signal.Update();
                //});
            }
            else
            {
                for (int i = updateStart; i < Math.Min(updateStart + updateStep, Signals.Count); i++)
                {
                    Signals[i].Update();
                }
                ////only a fraction (1/20) of all signals is processed each update loop to limit load
                //Parallel.For(updateStart, Math.Min(updateStart + updateStep, Signals.Count), new ParallelOptions() { MaxDegreeOfParallelism = System.Environment.ProcessorCount }, (i) =>
                //{
                //    Signals[i].Update();
                //});
            }
            updateStart += updateStep;
            if (updateStart >= Signals.Count)
                updateStart = 0;
        }

        /// <summary></summary>
        /// Build signal list from TDB
        /// </summary>
        private void BuildSignalList(Dictionary<int, int> platformList, ConcurrentBag<SignalWorldInfo> signalWorldList)
        {

            //  Determine the number of signals in the track Objects list
            int signalCount = trackDatabase.TrackItems.Count(item => item is SignalTrackItem || item is SpeedpostTrackItem);

            // set general items and create sections
            Signals = new List<Signal>(signalCount);

            Signal.Initialize(this, trackDatabase);

            Dictionary<int, Signal> signalHeadList = new Dictionary<int, Signal>();

            for (int i = 1; i < trackDatabase.TrackNodes.Length; i++)
            {
                ScanSection(i, platformList, signalHeadList);
            }

            //  Only continue if one or more signals in route.
            if (Signals.Count > 0)
            {
                // using world cross-reference list, merge heads to single signal

                MergeHeads(signalWorldList, signalHeadList);

                Signals.RemoveAll(item => item == null);
                //re-index the elements
                for (int i = 0; i < Signals.Count; i++)
                {
                    Signals[i].ResetIndex(i);
                }
            }
            else
            {
                Signals = new List<Signal>();
            }
        }

        /// <summary>
        /// Split backfacing signals
        /// </summary>
        private void SplitBackfacing()
        {
            List<Signal> backfacingSignals = new List<Signal>();
            // Loop through all signals to check on Backfacing heads
            foreach (Signal signal in Signals)
            {
                if (signal.SignalType == SignalCategory.Signal && signal.WorldObject?.Backfacing.Count > 0)
                {
                    // create new signal - copy of existing signal
                    // use Backfacing flags and reset head indication
                    Signal newSignal = new Signal(Signals.Count + backfacingSignals.Count, signal)
                    {
                        TrackItemRefIndex = 0
                    };

                    newSignal.WorldObject.UpdateFlags(signal.WorldObject.FlagsSetBackfacing);
                    newSignal.WorldObject.HeadsSet.SetAll(false);

                    // loop through the list with headreferences, check this agains the list with backfacing heads
                    // use the TDBreference to find the actual head
                    bool backfacingHeads = false;

                    foreach (KeyValuePair<int, int> headRef in signal.WorldObject.HeadReference)
                    {
                        foreach (int headIndex in signal.WorldObject.Backfacing)
                        {
                            if (headRef.Value == headIndex)
                            {
                                for (int k = signal.SignalHeads.Count - 1; k >= 0; k--)
                                {
                                    SignalHead head = signal.SignalHeads[k];

                                    // backfacing head found - add to new signal, set to remove from exising signal
                                    if (head.TDBIndex == headRef.Key)
                                    {
                                        signal.SignalHeads.RemoveAt(k);
                                        backfacingHeads = true;
                                        head.ResetMain(newSignal);
                                        newSignal.SignalHeads.Add(head);
                                    }
                                }
                            }

                            // update flags for available heads
                            newSignal.WorldObject.HeadsSet[headIndex] = true;
                            signal.WorldObject.HeadsSet[headIndex] = false;
                        }
                    }

                    // check if there were actually any backfacing signal heads
                    if (backfacingHeads)
                    {
                        // Check direction of heads to set correct direction for signal
                        if (signal.SignalHeads.Count > 0)
                        {
                            if (trackDatabase.TrackItems[signal.SignalHeads[0].TDBIndex] is SignalTrackItem oldItem
                                && signal.TrackDirection != oldItem.Direction)
                            {
                                signal.TrackDirection = oldItem.Direction;
                                signal.TrackTraveller = signal.TrackTraveller.Reverse();                           // reverse //
                            }
                        }

                        if (trackDatabase.TrackItems[newSignal.SignalHeads[0].TDBIndex] is SignalTrackItem newItem
                            && newSignal.TrackDirection != newItem.Direction)
                        {
                            newSignal.TrackDirection = newItem.Direction;
                            newSignal.TrackTraveller = newSignal.TrackTraveller.Reverse();                           // reverse //
                        }

                        // set correct trRefIndex for this signal, and set cross-reference for all backfacing trRef items
                        if (trackDatabase.TrackItemSelectors.TryGetValue(newSignal.TrackNode, out TrackItemIndex trackItemSelector)
                            && !trackItemSelector.TrackItems.IsDefaultOrEmpty)
                        {
                            for (int i = 0; i < trackItemSelector.TrackItems.Length; i++)
                            {
                                int tdbRef = trackItemSelector.TrackItems[i];
                                if (trackDatabase.TrackItems[tdbRef] is SignalTrackItem)
                                {
                                    foreach (SignalHead head in newSignal.SignalHeads)
                                    {
                                        if (tdbRef == head.TDBIndex)
                                        {
                                            TrackItemSignalIndex[tdbRef] = newSignal.Index;
                                            newSignal.TrackItemRefIndex = i;

                                            // remove this key from the original signal //
                                            signal.WorldObject.HeadReference.Remove(tdbRef);
                                        }
                                    }
                                }
                            }

                            // reset cross-references for original signal (it may have been set for a backfacing head)
                            for (int i = 0; i < trackItemSelector.TrackItems.Length; i++)
                            {
                                int tdbRef = trackItemSelector.TrackItems[i];
                                if (trackDatabase.TrackItems[tdbRef] is SignalTrackItem)
                                {
                                    foreach (SignalHead head in signal.SignalHeads)
                                    {
                                        if (tdbRef == head.TDBIndex)
                                        {
                                            TrackItemSignalIndex[tdbRef] = signal.Index;
                                            signal.TrackItemRefIndex = i;

                                            // remove this key from the new signal //
                                            newSignal.WorldObject.HeadReference.Remove(tdbRef);
                                        }
                                    }
                                }
                            }
                        }

                        // add new signal to interim list
                        backfacingSignals.Add(newSignal);
                    }
                }
            }
            // remove existings signals heads remain
            //            Signals.RemoveAll(signal => signal.SignalHeads.Count <= 0);
            Signals.AddRange(backfacingSignals);
        }

        /// <summary>
        /// ScanSection : This method checks a section in the TDB for signals or speedposts
        /// </summary>
        private void ScanSection(int index, Dictionary<int, int> platformList, Dictionary<int, Signal> signalHeadList)
        {
            if (trackDatabase.TrackNodes[index] is EndNode)
                return;

            //  Is it a vector node then it may contain objects.
            if (trackDatabase.TrackNodes[index] is VectorNode &&
                trackDatabase.TrackItemSelectors.TryGetValue(index, out TrackItemIndex trackItemSelector) &&
                !trackItemSelector.TrackItems.IsDefaultOrEmpty)
            {
                // Any objects ?
                for (int i = 0; i < trackItemSelector.TrackItems.Length; i++)
                {
                    int tdbRef = trackItemSelector.TrackItems[i];
                    FreeTrainSimulator.Models.Track.TrackItemBase trackItem = trackDatabase.TrackItems[tdbRef];
                    if (trackItem is null or EmptyTrackItem)
                        continue;

                    switch (trackItem)
                    {
                        // Track Item is signal
                        case SignalTrackItem sigItem:
                            if (AddSignal(index, i, sigItem, tdbRef, signalHeadList))
                            {
                                TrackItemSignalIndex[tdbRef] = Signals.Count - 1;
                            }
                            else
                            {
                                TrackItemSignalIndex[tdbRef] = -1;
                            }
                            break;

                        // Track Item is speedpost
                        case SpeedpostTrackItem speedItem:
                            TrackItemSignalIndex[tdbRef] = AddSpeed(index, i, speedItem, tdbRef) ? Signals.Count - 1 : -1;
                            break;

                        // Track Item is milepost
                        case MilepostTrackItem milepostItem:
                            int milepostIndex = AddMilepost(milepostItem, tdbRef);
                            TrackItemSignalIndex[tdbRef] = milepostIndex;
                            break;

                        case PlatformTrackItem:
                            if (platformList.TryGetValue(tdbRef, out int value))
                            {
                                Trace.TraceInformation("Double reference to platform ID {0} in nodes {1} and {2}\n", tdbRef, value, index);
                            }
                            else
                            {
                                platformList.Add(tdbRef, index);
                            }
                            break;

                        case SidingTrackItem:
                            if (platformList.TryGetValue(tdbRef, out int sidingValue))
                            {
                                Trace.TraceInformation("Double reference to siding ID {0} in nodes {1} and {2}\n", tdbRef, sidingValue, index);
                            }
                            else
                            {
                                platformList.Add(tdbRef, index);
                            }
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// Merge Heads
        /// </summary>
        private void MergeHeads(ConcurrentBag<SignalWorldInfo> signalWorldList, Dictionary<int, Signal> signalHeadList)
        {
            foreach (SignalWorldInfo signalWorldInfo in signalWorldList)
            {
                Signal MainSignal = null;

                if (signalWorldInfo.HeadReference.Count > 1)
                {

                    foreach (KeyValuePair<int, int> thisReference in signalWorldInfo.HeadReference)
                    {
                        if (signalHeadList.TryGetValue(thisReference.Key, out Signal value))
                        {
                            if (MainSignal == null)
                            {
                                MainSignal = value;
                            }
                            else
                            {
                                Signal AddSignal = value;
                                if (MainSignal.TrackNode != AddSignal.TrackNode)
                                {
                                    Trace.TraceWarning("Signal head {0} in different track node than signal head {1} of same signal", MainSignal.TrackItemIndex, thisReference.Key);
                                    MainSignal = null;
                                    break;
                                }
                                foreach (SignalHead thisHead in AddSignal.SignalHeads)
                                {
                                    MainSignal.SignalHeads.Add(thisHead);
                                    Signals[AddSignal.Index] = null;
                                }
                            }
                        }
                        else
                        {
                            Trace.TraceInformation("Signal found in Worldfile but not in TDB - TDB Index : {0}", thisReference.Key);
                            MainSignal = null;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// This method adds a new Signal to the list.
        /// </summary>
        private bool AddSignal(int trackNode, int nodeIndex, SignalTrackItem sigItem, int tdbRef, Dictionary<int, Signal> signalHeadList)
        {
            VectorNode vectorNode = trackDatabase.TrackNodes[trackNode] as VectorNode;
            if (vectorNode == null)
            {
                Trace.TraceInformation("Reference to invalid track node {0} for Signal {1}\n", trackNode, tdbRef);
                return false;
            }

            TrackTraveller? traveller = TrackTraveller.InitializeTraveller(sigItem.Location, vectorNode, sigItem.Direction, TrackDataBaseType.Rail, SignalPlacementTolerance);
            if (!traveller.HasValue)
            {
                Trace.TraceInformation("Cannot place traveller for Signal {0} at track node {1}\n", tdbRef, trackNode);
                return false;
            }

            Signal signal = new Signal(Signals.Count, SignalCategory.Signal, traveller.Value)
            {
                TrackDirection = sigItem.Direction,
                TrackNode = trackNode,
                TrackItemRefIndex = nodeIndex
            };
            signal.AddHead(nodeIndex, tdbRef, sigItem);

            if (!signalHeadList.TryAdd(tdbRef, signal))
            {
                Trace.TraceInformation("Invalid double TDBRef {0} in node {1}\n", tdbRef, trackNode);
                return false;
            }
            else
            {
                Signals.Add(signal);
            }
            return true;
        }

        /// <summary>
        /// Adds a new Speedpost to the list using legacy SpeedPostItem.
        /// Retained for runtime-created <see cref="TempSpeedPostItem"/> speed restriction posts.
        /// </summary>
        private void AddSpeed(int trackNode, int nodeIndex, SpeedPostItem speedItem, int tdbRef)
        {
            VectorNode vectorNode = RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.TrackNodes[trackNode] as VectorNode;
            if (vectorNode == null)
                return;

            TrackTraveller? traveller = TrackTraveller.InitializeTraveller(speedItem.Location, vectorNode, TrackDirection.Reverse, TrackDataBaseType.Rail, SignalPlacementTolerance);
            if (!traveller.HasValue)
                return;

            TrackTraveller t = traveller.Value;

            double delta_angle = t.Heading - ((Math.PI / 2) - speedItem.Angle);
            float delta_float = MathHelper.WrapAngle((float)delta_angle);
            if (Math.Abs(delta_float) >= (Math.PI / 2))
                t = t.Reverse();

            Signal signal = new Signal(Signals.Count, SignalCategory.SpeedPost, t)
            {
                TrackDirection = t.Direction,
                TrackNode = trackNode,
                TrackItemRefIndex = nodeIndex,
            };
            signal.AddHead(nodeIndex, tdbRef, speedItem);
            Signals.Add(signal);
        }

        /// <summary>
        /// Adds a new Speedpost to the list.
        /// </summary>
        private bool AddSpeed(int trackNode, int nodeIndex, SpeedpostTrackItem speedItem, int tdbRef)
        {
            VectorNode vectorNode = trackDatabase.TrackNodes[trackNode] as VectorNode;
            if (vectorNode == null)
            {
                Trace.TraceWarning("Reference to invalid track node {0} for Speedpost {1}", trackNode, tdbRef);
                return false;
            }

            TrackTraveller? traveller = TrackTraveller.InitializeTraveller(speedItem.Location, vectorNode, TrackDirection.Reverse, TrackDataBaseType.Rail, SignalPlacementTolerance);
            if (!traveller.HasValue)
            {
                Trace.TraceWarning("Cannot place traveller for Speedpost {0} at track node {1} within {2} m", tdbRef, trackNode, SignalPlacementTolerance);
                return false;
            }

            TrackTraveller t = traveller.Value;

            double delta_angle = t.Heading - ((Math.PI / 2) - speedItem.Angle);
            float delta_float = MathHelper.WrapAngle((float)delta_angle);
            if (Math.Abs(delta_float) >= (Math.PI / 2))
                t = t.Reverse();

            Signal signal = new Signal(Signals.Count, SignalCategory.SpeedPost, t)
            {
                TrackDirection = t.Direction,
                TrackNode = trackNode,
                TrackItemRefIndex = nodeIndex,
            };
            signal.AddHead(nodeIndex, tdbRef, speedItem);
            Signals.Add(signal);
            return true;
        }

        /// <summary>
        /// Registers runtime-created speed restriction posts (from activity restricted speed zones)
        /// directly into the signal system and track circuits, without mutating the TrackDB.
        /// </summary>
        internal void AddRuntimeSpeedPosts(IList<TempSpeedPostItem> runtimeSpeedPosts)
        {
            if (runtimeSpeedPosts == null || runtimeSpeedPosts.Count == 0)
                return;

            foreach (TempSpeedPostItem speedItem in runtimeSpeedPosts)
            {
                // Create a traveller at the item's location to determine the track node
                TrackTraveller? itemTraveller = TrackTraveller.InitializeTraveller(speedItem.Location);
                if (!itemTraveller.HasValue || !itemTraveller.Value.OnTrack)
                    continue;

                int trackNodeIndex = itemTraveller.Value.TrackNodeIndex;

                // Create the Signal object via AddSpeed (nodeIndex and tdbRef are -1 since runtime items are not in TrackDB)
                int signalIndex = Signals.Count;
                AddSpeed(trackNodeIndex, -1, speedItem, -1);

                // Verify the signal was actually created
                if (Signals.Count <= signalIndex)
                    continue;

                Signal speedpost = Signals[signalIndex];

                // Find the track circuit section for this track node using cross-references
                if (!NodeCrossReferences.TryGetValue(trackNodeIndex, out TrackCircuitCrossReferences crossReferences) || crossReferences.Count == 0)
                    continue;

                // Create a traveller at the start of the vector node (same pattern as ProcessNodes)
                if (trackDatabase.TrackNodes[trackNodeIndex] is not VectorNode vectorNode || vectorNode.VectorSections.IsDefaultOrEmpty)
                    continue;

                VectorSectionNode firstSection = vectorNode.VectorSections[0];
                TrackTraveller? nodeStartTraveller = TrackTraveller.InitializeTraveller(firstSection.Location, vectorNode, TrackDirection.Ahead);
                if (!nodeStartTraveller.HasValue)
                    continue;

                // Compute absolute distance from node start (same as InsertNode)
                float speedpostDistance = speedpost.DistanceTo(nodeStartTraveller.Value);

                // Find the correct post-split circuit section using the offset
                int xrefIndex = crossReferences.GetCrossReferenceIndex(speedpostDistance, TrackDirection.Ahead);
                if (xrefIndex < 0)
                    continue;

                TrackCircuitSectionCrossReference crossRef = crossReferences[xrefIndex];
                TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[crossRef.Index];

                // Adjust distance to be relative to this section
                float distanceInSection = speedpostDistance - crossRef.OffsetLength[TrackDirection.Ahead];
                if (speedpost.TrackDirection == TrackDirection.Reverse)
                    distanceInSection = section.Length - distanceInSection;

                TrackCircuitSignalItem trackCircuitItem = new TrackCircuitSignalItem(speedpost, distanceInSection);
                TrackDirection direction = speedpost.TrackDirection.Reverse();
                TrackCircuitSignalList signalList = section.CircuitItems.TrackCircuitSpeedPosts[direction];

                if (direction == TrackDirection.Ahead)
                    signalList.Insert(0, trackCircuitItem);
                else
                    signalList.Add(trackCircuitItem);

                // Set the signal's track circuit cross-reference via the existing mechanism
                Signal.SetSignalCrossReference(section);
            }
        }

        /// <summary>
        /// This method adds a new Milepost to the list.
        /// </summary>
        private int AddMilepost(MilepostTrackItem milepostItem, int tdbRef)
        {
            Milepost milepost = new Milepost(tdbRef, milepostItem.DistanceValue);
            milepostList.Add(milepost);

            foundMileposts = milepostList.Count;
            return foundMileposts - 1;
        }

        /// <summary>
        /// Add the sigcfg reference to each signal object.
        /// </summary>
        private void AddSignalConfiguration(SignalConfigurationModel signalConfig)
        {
            foreach (Signal signal in Signals)
            {
                signal?.SetSignalType(signalConfig);
            }
        }

        /// <summary>
        /// Add info from signal world objects to signal
        /// </summary>
        private void AddWorldInfo(ConcurrentDictionary<int, SignalWorldInfo> signalWorldLookup, ConcurrentDictionary<int, int> speedpostWorldLookup, ConcurrentDictionary<int, SpeedpostWorldInfo> speedpostWorldList)
        {
            // loop through all signal and all heads
            foreach (Signal signal in Signals)
            {
                if (signal.SignalType == SignalCategory.Signal || signal.SignalType == SignalCategory.SpeedSignal)
                {
                    foreach (SignalHead head in signal.SignalHeads)
                    {
                        // get reference using TDB index from head
                        if (signalWorldLookup.TryGetValue(head.TDBIndex, out SignalWorldInfo result))
                            signal.WorldObject = result;
                    }
                }
                else
                {
                    SignalHead head = signal.SignalHeads[0];

                    if (speedpostWorldLookup.TryRemove(head.TDBIndex, out int speedPostIndex))
                    {
                        signal.SpeedPostWorldObject ??= speedpostWorldList[speedPostIndex];
                    }
                }
            }
        }//AddWorldInfo

        private void InitializeSignals()
        {
            foreach (Signal signal in Signals)
            {
                if (signal != null)
                {
                    if (signal.SignalType == SignalCategory.Signal || signal.SignalType == SignalCategory.SpeedSignal)
                    {
                        signal.Initialize();
                    }
                }
            }
        }

        /// <summary>
        /// FindByTrackItem : find required signalObj + signalHead
        /// </summary>
        public KeyValuePair<Signal, SignalHead>? FindByTrackItem(int trackItem)
        {
            foreach (Signal signal in Signals)
                foreach (SignalHead head in signal.SignalHeads)
                    if (trackDatabase.TrackItemSelectors[signal.TrackNode].TrackItems[head.TrackItemIndex] == trackItem)
                        return new KeyValuePair<Signal, SignalHead>(signal, head);
            return null;
        }//FindByTrItem

        /// <summary>
        /// Count number of normal signal heads
        /// </summary>
        private void SetNumSignalHeads()
        {
            foreach (Signal signal in Signals)
            {
                signal.SetNumberSignalHeads();
            }
        }

        /// <summary>
        /// Find_Next_Object_InRoute : find next item along path of train - using Route List (only forward)
        /// Objects to search for : SpeedPost, Signal
        ///
        /// Usage :
        ///   always set : RouteList, RouteNodeIndex, distance along RouteNode, fnType
        ///
        ///   from train :
        ///     optional : maxdistance
        ///
        /// returned :
        ///   >= 0 : signal object reference
        ///   -1  : end of track 
        ///   -3  : no item within required distance
        ///   -5  : end of authority
        ///   -6  : end of (sub)route
        /// </summary>
        internal TrackCircuitSignalItem FindNextObjectInRoute(TrackCircuitPartialPathRoute routePath, int routeIndex, float routePosition, float maxDistance, SignalFunctionType signalType, Train.TrainRouted train)
        {
            ArgumentNullException.ThrowIfNull(routePath);

            SignalItemFindState locstate = SignalItemFindState.None;
            // local processing state     //

            int actRouteIndex = routeIndex;      // present node               //
            TrackCircuitRouteElement routeElement = routePath[actRouteIndex];
            TrackDirection actDirection = routeElement.Direction;
            TrackCircuitSection section = routeElement.TrackCircuitSection;
            float totalLength = 0;
            float lengthOffset = routePosition;

            Signal foundObject = null;

            //
            // loop through trackcircuits until :
            //  - end of track or route is found
            //  - end of authorization is found
            //  - required item is found
            //  - max distance is covered
            //

            while (locstate == SignalItemFindState.None)
            {

                // normal signal
                if (signalType == SignalFunctionType.Normal)
                {
                    if (section.EndSignals[actDirection] != null)
                    {
                        foundObject = section.EndSignals[actDirection];
                        totalLength += (section.Length - lengthOffset);
                        locstate = SignalItemFindState.Item;
                    }
                }
                // speedpost
                else if (signalType == SignalFunctionType.Speed)
                {
                    TrackCircuitSignalList speedpostList = section.CircuitItems.TrackCircuitSpeedPosts[actDirection];
                    locstate = SignalItemFindState.None;

                    for (int i = 0; i < speedpostList.Count && locstate == SignalItemFindState.None;
                             i++)
                    {
                        TrackCircuitSignalItem speedpost = speedpostList[i];
                        if (speedpost.SignalLocation > lengthOffset)
                        {
                            SpeedInfo speedInfo = speedpost.Signal.SignalSpeed(SignalFunctionType.Speed);

                            // set signal in list if there is no train or if signal has active speed
                            if (train == null || (speedInfo != null && (speedInfo.Flag || speedInfo.Reset ||
                                (train.Train.IsFreight && speedInfo.FreightSpeed != -1) || (!train.Train.IsFreight && speedInfo.PassengerSpeed != -1))))
                            {
                                locstate = SignalItemFindState.Item;
                                foundObject = speedpost.Signal;
                                totalLength += (speedpost.SignalLocation - lengthOffset);
                            }
                            // also set signal in list if it is a speed signal as state of speed signal may change
                            else if (speedpost.Signal.SignalType == SignalCategory.SpeedSignal)
                            {
                                locstate = SignalItemFindState.Item;
                                foundObject = speedpost.Signal;
                                totalLength += (speedpost.SignalLocation - lengthOffset);
                            }
                        }
                    }
                }
                // other fn_types
                else
                {
                    TrackCircuitSignalList signalList = section.CircuitItems.TrackCircuitSignals[actDirection][(int)signalType];
                    locstate = SignalItemFindState.None;

                    foreach (TrackCircuitSignalItem signal in signalList)
                    {
                        if (signal.SignalLocation > lengthOffset)
                        {
                            locstate = SignalItemFindState.Item;
                            foundObject = signal.Signal;
                            totalLength += (signal.SignalLocation - lengthOffset);
                            break;
                        }
                    }
                }

                // next section accessed via next route element
                if (locstate == SignalItemFindState.None)
                {
                    totalLength += (section.Length - lengthOffset);
                    lengthOffset = 0;

                    int setSection = section.ActivePins[routeElement.OutPin[SignalLocation.NearEnd], (SignalLocation)routeElement.OutPin[SignalLocation.FarEnd]].Link;
                    actRouteIndex++;

                    if (setSection < 0)
                    {
                        locstate = SignalItemFindState.EndOfAuthority;
                    }
                    else if (actRouteIndex >= routePath.Count)
                    {
                        locstate = SignalItemFindState.EndOfPath;
                    }
                    else if (maxDistance > 0 && totalLength > maxDistance)
                    {
                        locstate = SignalItemFindState.PassedMaximumDistance;
                    }
                    else
                    {
                        routeElement = routePath[actRouteIndex];
                        actDirection = routeElement.Direction;
                        section = routeElement.TrackCircuitSection;
                    }
                }
            }

            return foundObject != null ? new TrackCircuitSignalItem(foundObject, totalLength) : new TrackCircuitSignalItem(locstate);
        }

        /// <summary>
        /// GetNextObject_InRoute : find next item along path of train - using Route List (only forward)
        ///
        /// Usage :
        ///   always set : Train (may be null), RouteList, RouteNodeIndex, distance along RouteNode, fn_type
        ///
        ///   from train :
        ///     optional : maxdistance
        ///
        /// returned :
        ///   >= 0 : signal object reference
        ///   -1  : end of track 
        ///   -2  : passed signal at danger
        ///   -3  : no item within required distance
        ///   -5  : end of authority
        ///   -6  : end of (sub)route
        /// </summary>
        // call without position
        internal SignalItemInfo GetNextObjectInRoute(Train.TrainRouted train, TrackCircuitPartialPathRoute routePath,
                    int routeIndex, float routePosition, float maxDistance, SignalItemType requiredType)
        {
            ArgumentNullException.ThrowIfNull(train);

            return GetNextObjectInRoute(train, routePath, routeIndex, routePosition, maxDistance, requiredType, train.Train.PresentPosition[train.Direction]);
        }

        // call with position
        internal SignalItemInfo GetNextObjectInRoute(Train.TrainRouted train, TrackCircuitPartialPathRoute routePath,
                    int routeIndex, float routePosition, float maxDistance, SignalItemType requiredType, TrackCircuitPosition position)
        {
            ArgumentNullException.ThrowIfNull(position);

            TrackCircuitSignalItem foundItem = null;

            float signalDistance = -1f;
            float speedpostDistance = -1f;

            bool findSignal = requiredType == SignalItemType.Any || requiredType == SignalItemType.Signal;

            TrackCircuitPartialPathRoute usedRoute = routePath;

            // if routeIndex is not valid, build temp route from present position to first node or signal

            if (routeIndex < 0)
            {
                List<int> Sections = ScanRoute(train.Train, position.TrackCircuitSectionIndex, position.Offset, position.Direction,
                    true, 200f, false, true, true, false, true, false, false, true, false, train?.Train.IsFreight ?? false);

                TrackCircuitPartialPathRoute route = new TrackCircuitPartialPathRoute();
                int prevSection = -2;

                foreach (int sectionIndex in Sections)
                {
                    TrackCircuitRouteElement routeElement = new TrackCircuitRouteElement(TrackCircuitSection.TrackCircuitList[Math.Abs(sectionIndex)],
                        sectionIndex > 0 ? TrackDirection.Ahead : TrackDirection.Reverse, prevSection);
                    route.Add(routeElement);
                    prevSection = Math.Abs(sectionIndex);
                }
                usedRoute = route;
                routeIndex = 0;
            }

            TrackCircuitSignalItem nextSignal = FindNextObjectInRoute(usedRoute, routeIndex, routePosition, maxDistance, SignalFunctionType.Normal, train);

            // always find signal to check for signal at danger
            SignalItemFindState signalState = nextSignal.SignalState;
            if (nextSignal.SignalState == SignalItemFindState.Item)
            {
                signalDistance = nextSignal.SignalLocation;
                Signal foundSignal = nextSignal.Signal;
                if (foundSignal.SignalLR(SignalFunctionType.Normal) == SignalAspectState.Stop)
                {
                    signalState = SignalItemFindState.PassedDanger;
                }
                else if (train != null && foundSignal.EnabledTrain != train)
                {
                    signalState = SignalItemFindState.PassedDanger;
                    nextSignal.SignalState = signalState;  // do not return OBJECT_FOUND - signal is not valid
                }
            }

            // look for speedpost only if required
            if (requiredType == SignalItemType.Any || requiredType == SignalItemType.SpeedLimit)
            {
                TrackCircuitSignalItem nextSpeedpost = FindNextObjectInRoute(usedRoute, routeIndex, routePosition, maxDistance, SignalFunctionType.Speed, train);

                if (nextSpeedpost.SignalState == SignalItemFindState.Item)
                {
                    speedpostDistance = nextSpeedpost.SignalLocation;
                }

                if (signalDistance > 0 && speedpostDistance > 0)
                {
                    if (signalDistance < speedpostDistance)
                    {
                        if (findSignal)
                        {
                            foundItem = nextSignal;
                        }
                        else
                        {
                            foundItem = nextSpeedpost;
                            if (signalState == SignalItemFindState.PassedDanger)
                            {
                                foundItem.SignalState = signalState;
                            }
                        }
                    }
                    else
                    {
                        foundItem = nextSpeedpost;
                    }
                }
                else if (signalDistance > 0)
                {
                    foundItem = nextSignal;
                }
                else if (speedpostDistance > 0)
                {
                    foundItem = nextSpeedpost;
                }
            }
            else if (findSignal)
            {
                foundItem = nextSignal;
            }

            SignalItemInfo returnItem = foundItem == null
                ? new SignalItemInfo(SignalItemFindState.None)
                : foundItem.SignalState != SignalItemFindState.Item
                    ? new SignalItemInfo(foundItem.SignalState)
                    : new SignalItemInfo(foundItem.Signal, foundItem.SignalLocation);

            return returnItem;
        }

        public (Signal Signal, float Distance) GetSignalItemInfo(TrackCircuitCrossReferences trackCircuitXRefList, float offset, TrackDirection direction, float routeLength)
        {
            ArgumentNullException.ThrowIfNull(trackCircuitXRefList);

            TrackCircuitPosition position = new TrackCircuitPosition();
            position.SetPosition(trackCircuitXRefList, offset, direction);
            TrackCircuitPartialPathRoute route = BuildTempRoute(null, position.TrackCircuitSectionIndex, position.Offset, position.Direction, routeLength, true, false, false);
            SignalItemInfo signalInfo = GetNextObjectInRoute(null, route, 0, position.Offset, -1, SignalItemType.Signal, position);

            return (signalInfo?.SignalDetails, signalInfo.DistanceFound);
        }

        /// <summary>
        /// Gets the Track Monitor Aspect from the MSTS aspect (for the TCS) 
        /// </summary>
        public static TrackMonitorSignalAspect TranslateToTCSAspect(SignalAspectState state)
        {
            return state switch
            {
                SignalAspectState.Stop => TrackMonitorSignalAspect.Stop,
                SignalAspectState.StopAndProceed => TrackMonitorSignalAspect.StopAndProceed,
                SignalAspectState.Restricting => TrackMonitorSignalAspect.Restricted,
                SignalAspectState.Approach1 => TrackMonitorSignalAspect.Approach1,
                SignalAspectState.Approach2 => TrackMonitorSignalAspect.Approach2,
                SignalAspectState.Approach3 => TrackMonitorSignalAspect.Approach3,
                SignalAspectState.Clear1 => TrackMonitorSignalAspect.Clear1,
                SignalAspectState.Clear2 => TrackMonitorSignalAspect.Clear2,
                _ => TrackMonitorSignalAspect.None,
            };
        } // GetMonitorAspect

        /// <summary>
        /// Create Track Circuits
        /// <summary>
        private void CreateTrackCircuits()
        {

            // Create dummy element as first to keep indexes equal
            TrackCircuitSection.TrackCircuitList.Add(new TrackCircuitSection(this));

            // Create new default elements from new immutable track database
            for (int i = 1; i < trackDatabase.TrackNodes.Length; i++)
            {
                TrackNodeBase trackNode = trackDatabase.TrackNodes[i];
                TrackNodeConnectorIndex connectors = trackDatabase.TrackNodeConnectors[i];
                TrackCircuitSection defaultSection =
                    new TrackCircuitSection(trackNode, connectors, i);
                TrackCircuitSection.TrackCircuitList.Add(defaultSection);
            }

            Dictionary<int, CrossOverInfo> crossoverList = new Dictionary<int, CrossOverInfo>();

            // Build crossover pairing map from new immutable track database
            Dictionary<int, int> crossoverPairing = new Dictionary<int, int>();
            foreach (FreeTrainSimulator.Models.Track.TrackItemBase item in trackDatabase.TrackItems)
            {
                if (item is CrossoverTrackItem crossOverItem)
                    crossoverPairing[crossOverItem.TrackItemIndex] = crossOverItem.LinkedCrossoverItem;
            }

            // loop through original default elements
            // collect track items
            int originalNodes = TrackCircuitSection.TrackCircuitList.Count;
            for (int i = 1; i < originalNodes; i++)
            {
                ProcessNodes(i, crossoverPairing, crossoverList);
            }

            // Delete MilepostList as it is no more needed
            Trace.TraceInformation($"[Migration] Milepost processing complete: {foundMileposts} mileposts indexed " +
                $"({TrackItemSignalIndex.Count} total TrackItemSignalIndex entries before re-indexing).");
            foundMileposts = -1;
            milepostList = null;

            // loop through original default elements
            // split on crossover items
            originalNodes = TrackCircuitSection.TrackCircuitList.Count;
            int nextNode = originalNodes;
            foreach (KeyValuePair<int, CrossOverInfo> crossOver in crossoverList)
            {
                nextNode = SplitNodesCrossover(crossOver.Value, nextNode);
            }

            // loop through original default elements
            // split on normal signals
            originalNodes = TrackCircuitSection.TrackCircuitList.Count;
            nextNode = originalNodes;

            for (int i = 1; i < originalNodes; i++)
            {
                nextNode = SplitNodesSignals(i, nextNode);
            }

            // loop through all items
            // perform link test
            originalNodes = TrackCircuitSection.TrackCircuitList.Count;
            nextNode = originalNodes;
            for (int i = 1; i < originalNodes; i++)
            {
                nextNode = PerformLinkTest(i, nextNode);
            }

            // loop through all items
            // reset active links
            // set fixed active links for none-junction links
            // set trailing junction flags
            originalNodes = TrackCircuitSection.TrackCircuitList.Count;
            for (int i = 1; i < originalNodes; i++)
            {
                SetActivePins(i);
            }

            // Set cross-reference — write directly into NodeCrossReferences
            for (int i = 1; i < originalNodes; i++)
            {
                SetCrossReference(i, NodeCrossReferences);
            }
            for (int i = 1; i < originalNodes; i++)
            {
                SetCrossReferenceCrossOver(i, NodeCrossReferences);
            }

            // Set cross-reference for signals
            foreach (TrackCircuitSection section in TrackCircuitSection.TrackCircuitList)
            {
                Signal.SetSignalCrossReference(section);
            }

            // Set default next signal and fixed route information
            foreach (Signal signal in Signals)
            {
                signal.SetSignalDefaultNextSignal();
            }
        }

        /// <summary>
        /// ProcessNodes
        /// </summary>
        private void ProcessNodes(int nodeIndex, Dictionary<int, int> crossoverPairing, Dictionary<int, CrossOverInfo> crossoverList)
        {

            // Check if original tracknode had trackitems
            TrackCircuitSection circuit = TrackCircuitSection.TrackCircuitList[nodeIndex];

            if (trackDatabase.TrackNodes[circuit.OriginalIndex] is VectorNode vectorNode
                && trackDatabase.TrackItemSelectors.TryGetValue(circuit.OriginalIndex, out TrackItemIndex trackItemSelector)
                && !trackItemSelector.TrackItems.IsDefaultOrEmpty)
            {
                // Create traveller at start of section to calculate distances
                VectorSectionNode firstSection = vectorNode.VectorSections[0];
                TrackTraveller? traveller = TrackTraveller.InitializeTraveller(firstSection.Location, vectorNode, TrackDirection.Ahead);
                if (traveller == null)
                    return;

                // Process all items (do not split yet)
                float[] lastDistance = new float[2] { -1.0f, -1.0f };
                for (int i = 0; i < trackItemSelector.TrackItems.Length; i++)
                {
                    int tdbRef = trackItemSelector.TrackItems[i];
                    FreeTrainSimulator.Models.Track.TrackItemBase trackItem = trackDatabase.TrackItems[tdbRef];
                    if (trackItem is not null and not EmptyTrackItem)
                    {
                        lastDistance = InsertNode(circuit, trackItem, traveller.Value, circuit.OriginalIndex, lastDistance, crossoverPairing, crossoverList);
                    }
                }
            }
        }

        /// <summary>
        /// InsertNode
        /// </summary>
        private float[] InsertNode(TrackCircuitSection circuit, FreeTrainSimulator.Models.Track.TrackItemBase trackItem, in TrackTraveller traveller, int nodeIndex, float[] lastDistance, Dictionary<int, int> crossoverPairing, Dictionary<int, CrossOverInfo> crossoverList)
        {

            float[] newLastDistance = new float[2] { lastDistance[0], lastDistance[1] };

            switch (trackItem)
            {
                // Insert signal
                case SignalTrackItem:
                {
                    if (TrackItemSignalIndex.TryGetValue(trackItem.TrackItemIndex, out int signalIndex) && signalIndex >= 0)
                    {
                        Signal signal = Signals[signalIndex];

                        float signalDistance = signal.DistanceTo(traveller);
                        if (signal.TrackDirection == TrackDirection.Reverse)
                        {
                            signalDistance = circuit.Length - signalDistance;
                        }

                        for (int i = 0; i < OrtsSignalTypeCount; i++)
                        {
                            if (signal.OrtsSignalType(i))
                            {
                                TrackCircuitSignalItem trackCircuitItem = new TrackCircuitSignalItem(signal, signalDistance);

                                TrackDirection direction = signal.TrackDirection.Reverse();
                                TrackCircuitSignalList signalList = circuit.CircuitItems.TrackCircuitSignals[direction][i];

                                // if signal is SPEED type, insert in speedpost list
                                if (i == SignalFunctionType.Speed)
                                {
                                    signalList = circuit.CircuitItems.TrackCircuitSpeedPosts[direction];
                                }

                                if (!signalList.Where(item => item.Signal == signal).Any())
                                {
                                    if (direction == TrackDirection.Ahead)
                                    {
                                        signalList.Insert(0, trackCircuitItem);
                                    }
                                    else
                                    {
                                        signalList.Add(trackCircuitItem);
                                    }
                                }
                            }
                        }
                        newLastDistance[(int)signal.TrackDirection] = signalDistance;
                    }
                    break;
                }

                // Insert speedpost
                case SpeedpostTrackItem:
                {
                    if (TrackItemSignalIndex.TryGetValue(trackItem.TrackItemIndex, out int speedpostIndex) && speedpostIndex >= 0)
                    {
                        Signal speedpost = Signals[speedpostIndex];
                        float speedpostDistance = speedpost.DistanceTo(traveller);
                        if (speedpost.TrackDirection == TrackDirection.Reverse)
                        {
                            speedpostDistance = circuit.Length - speedpostDistance;
                        }

                        if (speedpostDistance == lastDistance[(int)speedpost.TrackDirection]) // if at same position as last item
                        {
                            speedpostDistance += 0.001f;  // shift 1 mm so it will be found
                        }

                        TrackCircuitSignalItem trackCircuitItem = new TrackCircuitSignalItem(speedpost, speedpostDistance);

                        TrackDirection direction = speedpost.TrackDirection.Reverse();
                        TrackCircuitSignalList signalList = circuit.CircuitItems.TrackCircuitSpeedPosts[direction];

                        if (direction == TrackDirection.Ahead)
                        {
                            signalList.Insert(0, trackCircuitItem);
                        }
                        else
                        {
                            signalList.Add(trackCircuitItem);
                        }

                        newLastDistance[(int)speedpost.TrackDirection] = speedpostDistance;
                    }
                    break;
                }

                // Insert milepost
                case MilepostTrackItem:
                {
                    if (TrackItemSignalIndex.TryGetValue(trackItem.TrackItemIndex, out int milepostIndex) && milepostIndex >= 0)
                    {
                        Milepost milepost = milepostList[milepostIndex];
                        float milepostDistance = traveller.DistanceTo(trackItem.Location) ?? -1f;

                        TrackCircuitMilepost trackCircuitMilepost = new TrackCircuitMilepost(milepost, milepostDistance, circuit.Length - milepostDistance);

                        circuit.CircuitItems.TrackCircuitMileposts.Add(trackCircuitMilepost);
                    }
                    break;
                }

                // Insert crossover in special crossover list
                case CrossoverTrackItem crossoverItem:
                {
                    float cdist = traveller.DistanceTo(crossoverItem.Location,
                        trackDatabase.TrackNodes[nodeIndex] as VectorNode) ?? -1f;

                    int crossOverId = crossoverItem.TrackItemIndex;
                    int crossId = crossoverPairing.TryGetValue(crossOverId, out int pairedId) ? pairedId : -1;

                    // search in Dictionary for combined item
                    if (crossId >= 0 && crossoverList.TryGetValue(crossId, out CrossOverInfo value))
                    {
                        value.Update(cdist, circuit.Index);
                    }
                    else
                    {
                        crossoverList.Add(crossOverId, new CrossOverInfo(cdist, 0f, circuit.Index, -1, crossOverId, crossId, crossoverItem.ShapeIndex));
                    }
                    break;
                }
            }

            return newLastDistance;
        }

        /// <summary>
        /// Split on Signals
        /// </summary>
        private static int SplitNodesSignals(int node, int nextNode)
        {
            int index = node;
            List<int> addIndex = new List<int>();

            // in direction 0, check original item only
            // keep list of added items
            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[index];

            int newIndex;
            if (section.CircuitType == TrackCircuitType.Normal)
            {
                addIndex.Add(node);

                List<TrackCircuitSignalItem> sectionSignals = section.CircuitItems.TrackCircuitSignals[0][SignalFunctionType.Normal];

                while (sectionSignals.Count > 0)
                {
                    TrackCircuitSignalItem signal = sectionSignals[0];
                    sectionSignals.RemoveAt(0);

                    newIndex = nextNode;
                    nextNode++;

                    TrackCircuitSection.SplitSection(index, newIndex, section.Length - signal.SignalLocation);
                    TrackCircuitSection newSection = TrackCircuitSection.TrackCircuitList[newIndex];
                    newSection.EndSignals[TrackDirection.Ahead] = signal.Signal;
                    section = TrackCircuitSection.TrackCircuitList[index];
                    addIndex.Add(newIndex);

                    // restore list (link is lost as item is replaced)
                    sectionSignals = section.CircuitItems.TrackCircuitSignals[0][SignalFunctionType.Normal];
                }
            }

            // in direction Heading.Reverse, check original item and all added items
            foreach (int actIndex in addIndex)
            {
                index = actIndex;

                while (index > 0)
                {
                    section = TrackCircuitSection.TrackCircuitList[index];

                    newIndex = -1;
                    if (section.CircuitType == TrackCircuitType.Normal)
                    {

                        List<TrackCircuitSignalItem> sectionSignals = section.CircuitItems.TrackCircuitSignals[TrackDirection.Reverse][SignalFunctionType.Normal];

                        if (sectionSignals.Count > 0)
                        {
                            TrackCircuitSignalItem signal = sectionSignals[0];
                            sectionSignals.RemoveAt(0);

                            newIndex = nextNode;
                            nextNode++;

                            TrackCircuitSection.SplitSection(index, newIndex, signal.SignalLocation);
                            TrackCircuitSection newSection = TrackCircuitSection.TrackCircuitList[newIndex];
                            newSection.EndSignals[TrackDirection.Ahead] = null;
                            section = TrackCircuitSection.TrackCircuitList[index];
                            section.EndSignals[TrackDirection.Reverse] = signal.Signal;

                            // restore list (link is lost as item is replaced)
                            sectionSignals = section.CircuitItems.TrackCircuitSignals[TrackDirection.Reverse][SignalFunctionType.Normal];
                        }
                    }
                    index = section.CircuitItems.TrackCircuitSignals[TrackDirection.Reverse][SignalFunctionType.Normal].Count > 0 ? index : newIndex;
                }
            }
            return nextNode;
        }

        /// <summary>
        /// Split CrossOvers
        /// </summary>
        private static int SplitNodesCrossover(CrossOverInfo crossOver, int nextNode)
        {
            bool processCrossOver = true;
            int sectionIndex0 = 0;
            int sectionIndex1 = 0;

            if (crossOver.Details[SignalLocation.NearEnd].SectionIndex < 0 || crossOver.Details[SignalLocation.FarEnd].SectionIndex < 0)
            {
                Trace.TraceWarning($"Incomplete crossover : indices {crossOver.Details[SignalLocation.NearEnd].ItemIndex} and {crossOver.Details[SignalLocation.FarEnd].ItemIndex}");
                processCrossOver = false;
            }
            if (crossOver.Details[SignalLocation.NearEnd].SectionIndex == crossOver.Details[SignalLocation.FarEnd].SectionIndex)
            {
                Trace.TraceWarning($"Invalid crossover : indices {crossOver.Details[SignalLocation.NearEnd].ItemIndex} and {crossOver.Details[SignalLocation.FarEnd].ItemIndex} : equal section : {crossOver.Details[SignalLocation.NearEnd].SectionIndex}");
                processCrossOver = false;
            }

            if (processCrossOver)
            {
                sectionIndex0 = GetCrossOverSectionIndex(crossOver.Details[SignalLocation.NearEnd]);
                sectionIndex1 = GetCrossOverSectionIndex(crossOver.Details[SignalLocation.FarEnd]);

                if (sectionIndex0 < 0 || sectionIndex1 < 0)
                {
                    processCrossOver = false;
                }
            }

            if (processCrossOver)
            {
                int newSection0 = nextNode;
                nextNode++;
                int newSection1 = nextNode;
                nextNode++;
                int jnSection = nextNode;
                nextNode++;

                TrackCircuitSection.SplitSection(sectionIndex0, newSection0, crossOver.Details[SignalLocation.NearEnd].Position);
                TrackCircuitSection.SplitSection(sectionIndex1, newSection1, crossOver.Details[SignalLocation.FarEnd].Position);

                TrackCircuitSection.AddCrossoverJunction(sectionIndex0, newSection0, sectionIndex1, newSection1, jnSection, crossOver);
            }

            return nextNode;
        }

        /// <summary>
        /// Get cross-over section index
        /// </summary>
        private static int GetCrossOverSectionIndex(CrossOverInfo.Detail crossOver)
        {
            int sectionIndex = crossOver.SectionIndex;
            float position = crossOver.Position;
            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[sectionIndex];

            while (position > 0 && position > section.Length)
            // while (position > 0 && position > section.Length && section.OriginalIndex == firstSectionOriginalIndex)
            {
                int prevSection = sectionIndex;
                position -= section.Length;
                crossOver.Position = position;
                sectionIndex = section.Pins[TrackDirection.Reverse, SignalLocation.NearEnd].Link;

                if (sectionIndex > 0)
                {
                    section = TrackCircuitSection.TrackCircuitList[sectionIndex];
                    if (section.CircuitType == TrackCircuitType.Crossover)
                    {
                        if (section.Pins[TrackDirection.Ahead, SignalLocation.NearEnd].Link == prevSection)
                        {
                            sectionIndex = section.Pins[TrackDirection.Reverse, SignalLocation.NearEnd].Link;
                        }
                        else
                        {
                            sectionIndex = section.Pins[TrackDirection.Reverse, SignalLocation.FarEnd].Link;
                        }
                        section = TrackCircuitSection.TrackCircuitList[sectionIndex];
                    }
                }
                else
                {
                    position = -1;  // no position found //
                }
            }

            if (position < 0)
            {
                Trace.TraceWarning($"Cannot locate CrossOver {crossOver.ItemIndex} in Section {crossOver.SectionIndex}");
                sectionIndex = -1;
            }

            return sectionIndex;
        }

        /// <summary>
        /// Check pin links
        /// </summary>
        private static int PerformLinkTest(int node, int nextNode)
        {

            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[node];

            foreach (TrackDirection direction in EnumExtension.GetValues<TrackDirection>())
            {
                foreach (SignalLocation pinLocation in EnumExtension.GetValues<SignalLocation>())
                {
                    int linkedNode = section.Pins[direction, pinLocation].Link;
                    TrackDirection linkedDirection = section.Pins[direction, pinLocation].Direction.Reverse();

                    if (linkedNode > 0)
                    {
                        TrackCircuitSection linkedSection = TrackCircuitSection.TrackCircuitList[linkedNode];

                        bool linkfound = false;
                        bool doublelink = false;
                        int doublenode = -1;

                        foreach (SignalLocation linkedPin in EnumExtension.GetValues<SignalLocation>())
                        {
                            if (linkedSection.Pins[linkedDirection, linkedPin].Link == node)
                            {
                                linkfound = true;
                                if (linkedSection.ActivePins[linkedDirection, linkedPin].Link == -1)
                                {
                                    linkedSection.ActivePins[linkedDirection, linkedPin] = linkedSection.ActivePins[linkedDirection, linkedPin].FromLink(node);
                                }
                                else
                                {
                                    doublelink = true;
                                    doublenode = linkedSection.ActivePins[linkedDirection, linkedPin].Link;
                                }
                            }
                        }

                        if (!linkfound)
                        {
                            Trace.TraceWarning("Ignored invalid track node {0} pin [{1},{2}] link to track node {3}", node, direction, pinLocation, linkedNode);
                            int endNode = nextNode;
                            nextNode++;
                            TrackCircuitSection.InsertEndNode(node, direction, pinLocation, endNode);
                        }

                        if (doublelink)
                        {
                            Trace.TraceWarning("Ignored invalid track node {0} pin [{1},{2}] link to track node {3}; already linked to track node {4}", node, direction, pinLocation, linkedNode, doublenode);
                            int endNode = nextNode;
                            nextNode++;
                            TrackCircuitSection.InsertEndNode(node, direction, pinLocation, endNode);
                        }
                    }
                    else if (linkedNode == 0)
                    {
                        Trace.TraceWarning("Ignored invalid track node {0} pin [{1},{2}] link to track node {3}", node, direction, pinLocation, linkedNode);
                        int endNode = nextNode;
                        nextNode++;
                        TrackCircuitSection.InsertEndNode(node, direction, pinLocation, endNode);
                    }
                }
            }

            return nextNode;
        }

        /// <summary>
        /// set active pins for non-junction links
        /// </summary>
        private static void SetActivePins(int node)
        {
            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[node];

            foreach (TrackDirection direction in EnumExtension.GetValues<TrackDirection>())
            {
                foreach (SignalLocation pinLocation in EnumExtension.GetValues<SignalLocation>())
                {
                    if (section.Pins[direction, pinLocation].Link > 0)
                    {
                        TrackCircuitSection nextSection;
                        if (section.CircuitType == TrackCircuitType.Junction)
                        {
                            nextSection = TrackCircuitSection.TrackCircuitList[section.Pins[direction, pinLocation].Link];

                            if (section.Pins[direction, SignalLocation.FarEnd].Link > 0)    // Junction end
                            {
                                section.ActivePins[direction, pinLocation] = section.Pins[direction, pinLocation].FromLink(-1);
                            }
                            else
                            {
                                section.ActivePins[direction, pinLocation] = section.Pins[direction, pinLocation];
                            }
                        }
                        else if (section.CircuitType == TrackCircuitType.Crossover)
                        {
                            nextSection = TrackCircuitSection.TrackCircuitList[section.Pins[direction, pinLocation].Link];

                            section.ActivePins[direction, pinLocation] = section.Pins[direction, pinLocation].FromLink(-1);
                        }
                        else
                        {
                            nextSection = TrackCircuitSection.TrackCircuitList[section.Pins[direction, pinLocation].Link];

                            section.ActivePins[direction, pinLocation] = section.Pins[direction, pinLocation];
                        }

                        if (nextSection?.CircuitType == TrackCircuitType.Crossover)
                        {
                            section.ActivePins[direction, pinLocation] = section.ActivePins[direction, pinLocation].FromLink(-1);
                        }
                        else if (nextSection?.CircuitType == TrackCircuitType.Junction)
                        {
                            TrackDirection nextDirection = section.Pins[direction, pinLocation].Direction.Reverse();
                            if (nextSection.Pins[nextDirection, SignalLocation.FarEnd].Link > 0)
                            {
                                section.ActivePins[direction, pinLocation] = section.ActivePins[direction, pinLocation].FromLink(-1);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// set cross-reference to tracknodes
        /// </summary>
        private static void SetCrossReference(int node, Dictionary<int, TrackCircuitCrossReferences> nodeCrossReferences)
        {
            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[node];
            if (section.OriginalIndex > 0 && section.CircuitType != TrackCircuitType.Crossover)
            {
                if (!nodeCrossReferences.TryGetValue(section.OriginalIndex, out TrackCircuitCrossReferences crossReference))
                {
                    crossReference = new TrackCircuitCrossReferences();
                    nodeCrossReferences[section.OriginalIndex] = crossReference;
                }

                float offset0 = section.OffsetLength[SignalLocation.NearEnd];
                float offset1 = section.OffsetLength[SignalLocation.FarEnd];

                TrackCircuitSectionCrossReference newReference = new TrackCircuitSectionCrossReference(section.Index, section.Length, section.OffsetLength[SignalLocation.NearEnd], section.OffsetLength[SignalLocation.FarEnd]);

                bool inserted = false;

                for (int i = 0; i < crossReference.Count && !inserted; i++)
                {
                    TrackCircuitSectionCrossReference reference = crossReference[i];
                    if (offset0 < reference.OffsetLength[TrackDirection.Ahead])
                    {
                        crossReference.Insert(i, newReference);
                        inserted = true;
                    }
                    else if (offset1 > reference.OffsetLength[TrackDirection.Reverse])
                    {
                        crossReference.Insert(i, newReference);
                        inserted = true;
                    }
                }

                if (!inserted)
                {
                    crossReference.Add(newReference);
                }
            }
        }

        /// <summary>
        /// set cross-reference to tracknodes for CrossOver items
        /// </summary>
        private static void SetCrossReferenceCrossOver(int node, Dictionary<int, TrackCircuitCrossReferences> nodeCrossReferences)
        {
            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[node];
            if (section.OriginalIndex > 0 && section.CircuitType == TrackCircuitType.Crossover)
            {
                foreach (SignalLocation pinLocation in EnumExtension.GetValues<SignalLocation>())
                {
                    int prevIndex = section.Pins[TrackDirection.Ahead, pinLocation].Link;
                    TrackCircuitSection prevSection = TrackCircuitSection.TrackCircuitList[prevIndex];

                    if (!nodeCrossReferences.TryGetValue(prevSection.OriginalIndex, out TrackCircuitCrossReferences crossReference))
                    {
                        crossReference = new TrackCircuitCrossReferences();
                        nodeCrossReferences[prevSection.OriginalIndex] = crossReference;
                    }

                    TrackCircuitSectionCrossReference newReference = new TrackCircuitSectionCrossReference(section.Index, section.Length, section.OffsetLength[SignalLocation.NearEnd], section.OffsetLength[SignalLocation.FarEnd]);

                    bool inserted = false;
                    for (int i = 0; i < crossReference.Count && !inserted; i++)
                    {
                        TrackCircuitSectionCrossReference reference = crossReference[i];
                        if (reference.Index == prevIndex)
                        {
                            newReference.OffsetLength[TrackDirection.Ahead] = reference.OffsetLength[TrackDirection.Ahead];
                            newReference.OffsetLength[TrackDirection.Reverse] = reference.OffsetLength[TrackDirection.Reverse] + reference.Length;
                            crossReference.Insert(i, newReference);
                            inserted = true;
                        }
                    }

                    if (!inserted)
                    {
                        Trace.TraceWarning($"ERROR : cannot find XRef for leading track to crossover {node}");
                    }
                }
            }
        }

        /// <summary>
        /// Set physical switch
        /// </summary>
        public void SetSwitch(int nodeIndex, int switchPos, TrackCircuitSection section)
            => SetSwitch(nodeIndex, switchPos, section, true);

        internal void SetSwitch(int nodeIndex, int switchPos, TrackCircuitSection section, bool updateLinkedSignals)
        {
            ArgumentNullException.ThrowIfNull(section);

            if (MultiPlayerManager.NoAutoSwitch())
                return;
            RuntimeDataResolver.Instance.TrackWorld.SwitchStates[nodeIndex] = switchPos;
            section.JunctionLastRoute = switchPos;

            if (!updateLinkedSignals)
                return;

            // update any linked signals - perform state update only (to avoid problems with route setting)
            foreach (int i in section.LinkedSignals ?? Enumerable.Empty<int>())
            {
                Signals[i].StateUpdate();
            }
        }

        /// <summary>
        /// Node control track clearance update request
        /// </summary>
        public void RequestClearNode(Train.TrainRouted train, TrackCircuitPartialPathRoute routePart)
        {
            ArgumentNullException.ThrowIfNull(train);
            ArgumentNullException.ThrowIfNull(routePart);

            TrackCircuitRouteElement routeElement = null;
            List<int> sectionsInRoute = new List<int>();

            float clearedDistanceM = 0.0f;
            EndAuthorityType endAuthority = EndAuthorityType.NoPathReserved;
            float maxDistance = train.Train.MaxDistanceCheckedAhead;

            int lastReserved = train.Train.EndAuthorities[train.Direction].LastReservedSection;
            int endListIndex = -1;

            bool furthestRouteCleared = false;

            TrackCircuitPartialPathRoute subPathRoute = new TrackCircuitPartialPathRoute(train.Train.ValidRoutes[train.Direction]);
            TrackCircuitPosition position = new TrackCircuitPosition(train.Train.PresentPosition[train.Direction]);

            // for loop detection, set occupied sections in sectionsInRoute list - but remove present position
            foreach (TrackCircuitSection occSection in train.Train.OccupiedTrack)
            {
                sectionsInRoute.Add(occSection.Index);
            }

            // correct for invalid combination of present position and occupied sections
            if (sectionsInRoute.Count > 0 && position.TrackCircuitSectionIndex != sectionsInRoute.First() && position.TrackCircuitSectionIndex != sectionsInRoute.Last())
            {
                if (train.Train.PresentPosition[Direction.Backward].TrackCircuitSectionIndex == sectionsInRoute.First())
                {
                    for (int i = sectionsInRoute.Count - 1; i >= 0; i--)
                    {
                        if (sectionsInRoute[i] == position.TrackCircuitSectionIndex)
                        {
                            break;
                        }
                        else
                        {
                            sectionsInRoute.RemoveAt(i);
                        }
                    }
                }
                else if (train.Train.PresentPosition[Direction.Backward].TrackCircuitSectionIndex == sectionsInRoute.Last())
                {
                    for (int i = 0; i < sectionsInRoute.Count; i++)
                    {
                        if (sectionsInRoute[i] == position.TrackCircuitSectionIndex)
                        {
                            break;
                        }
                        else
                        {
                            sectionsInRoute.RemoveAt(i);
                        }
                    }
                }
            }

            sectionsInRoute.Remove(position.TrackCircuitSectionIndex);

            // check if last reserved on present route
            if (lastReserved > 0)
            {
                endListIndex = subPathRoute.GetRouteIndex(lastReserved, position.RouteListIndex);

                // check if backward in route - if so, route is valid and obstacle is in present section
                if (endListIndex < 0)
                {
                    int prevListIndex = -1;
                    for (int i = position.RouteListIndex; i >= 0 && prevListIndex < 0; i--)
                    {
                        routeElement = subPathRoute[i];
                        if (routeElement.TrackCircuitSection.Index == lastReserved)
                        {
                            prevListIndex = i;
                        }
                    }

                    if (prevListIndex < 0)     // section is really off route - perform request from present position
                    {
                        BreakDownRoute(position.TrackCircuitSectionIndex, train);
                    }
                }
            }

            int routeIndex;
            // if section is (still) set, check if this is at maximum distance
            if (endListIndex >= 0)
            {
                routeIndex = endListIndex;
                clearedDistanceM = train.Train.GetDistanceToTrain(lastReserved, 0.0f);

                if (clearedDistanceM > maxDistance)
                {
                    endAuthority = EndAuthorityType.MaxDistance;
                    furthestRouteCleared = true;
                }
                else
                {
                    for (int i = position.RouteListIndex + 1; i < routeIndex; i++)
                    {
                        sectionsInRoute.Add(subPathRoute[i].TrackCircuitSection.Index);
                    }
                }
            }
            else
            {
                routeIndex = position.RouteListIndex;   // obstacle is in present section
            }

            if (routeIndex < 0)
                return;//by JTang

            int lastRouteIndex = routeIndex;
            float offset = 0.0f;
            if (routeIndex == position.RouteListIndex)
            {
                offset = position.Offset;
            }

            TrackCircuitSection section;
            // if authority type is loop and loop section is still occupied by train, no need for any checks
            if (train.Train.LoopSection >= 0)
            {
                section = TrackCircuitSection.TrackCircuitList[train.Train.LoopSection];

                // test if train is really occupying this section
                TrackCircuitPartialPathRoute tempRoute = BuildTempRoute(train.Train, train.Train.PresentPosition[Direction.Backward].TrackCircuitSectionIndex, train.Train.PresentPosition[Direction.Backward].Offset,
                    train.Train.PresentPosition[Direction.Backward].Direction, train.Train.Length, true, true, false);

                if (tempRoute.GetRouteIndex(section.Index, 0) < 0)
                {
                    train.Train.OccupiedTrack.Clear();
                    foreach (TrackCircuitRouteElement element in tempRoute)
                    {
                        train.Train.OccupiedTrack.Add(element.TrackCircuitSection);
                    }
                }

                if (section.CircuitState.OccupiedByThisTrain(train.Train) ||
                    (section.CircuitState.TrainReserved != null && section.CircuitState.TrainReserved.Train == train.Train))
                {
                    furthestRouteCleared = true;
                    endAuthority = EndAuthorityType.Loop;
                }
                else
                {
                    // update trains ValidRoute to avoid continuation at wrong entry
                    int rearIndex = train.Train.PresentPosition[Direction.Backward].RouteListIndex;
                    int nextIndex = routePart.GetRouteIndex(train.Train.LoopSection, rearIndex);
                    int firstIndex = routePart.GetRouteIndex(train.Train.LoopSection, 0);

                    if (firstIndex != nextIndex)
                    {
                        for (int i = 0; i < rearIndex; i++)
                        {
                            train.Train.ValidRoutes[train.Direction][i].Invalidate(); // invalidate route upto loop point
                        }
                        routePart = train.Train.ValidRoutes[train.Direction];
                    }

                    train.Train.LoopSection = -1;
                }
            }

            // check if present clearance is beyond required maximum distance
            // try to clear further ahead if required
            if (!furthestRouteCleared)
            {

                // check if train ahead still in last available section
                bool routeAvailable = true;
                section = routePart[routeIndex].TrackCircuitSection;

                float posOffset = position.Offset;
                TrackDirection posDirection = position.Direction;

                if (routeIndex > position.RouteListIndex)
                {
                    posOffset = 0;
                    posDirection = routePart[routeIndex].Direction;
                }

                Dictionary<Train, float> trainAhead = section.TestTrainAhead(train.Train, posOffset, posDirection);

                if (trainAhead.Count > 0)
                {
                    routeAvailable = false;

                    // if section is junction or crossover, use next section as last, otherwise use this section as last
                    if (section.CircuitType != TrackCircuitType.Junction && section.CircuitType != TrackCircuitType.Crossover)
                    {
                        lastRouteIndex = routeIndex - 1;
                    }
                }

                // train ahead has moved on, check next sections
                int startRouteIndex = routeIndex;

                while (routeIndex < routePart.Count && routeAvailable && !furthestRouteCleared)
                {
                    routeElement = routePart[routeIndex];
                    section = routeElement.TrackCircuitSection;

                    // check if section is in loop
                    if (sectionsInRoute.Contains(section.Index) ||
                        (routeIndex > startRouteIndex && section.Index == train.Train.PresentPosition[train.Direction].TrackCircuitSectionIndex))
                    {
                        endAuthority = EndAuthorityType.Loop;
                        train.Train.LoopSection = section.Index;
                        routeAvailable = false;

                        Trace.TraceInformation("Train {0} ({1}) : Looped at {2}", train.Train.Name, train.Train.Number, section.Index);
                    }
                    // check if section is access to pool
                    else if (train.Train.CheckPoolAccess(section.Index))
                    {
                        routeAvailable = false;
                        furthestRouteCleared = true;
                    }
                    // check if section is available
                    else if (section.GetSectionStateClearNode(train, routeElement.Direction, routePart))
                    {
                        lastReserved = section.Index;
                        lastRouteIndex = routeIndex;
                        sectionsInRoute.Add(section.Index);
                        clearedDistanceM += section.Length - offset;

                        if (section.CircuitState.OccupiedByOtherTrains(train))
                        {
                            bool trainIsAhead = false;

                            // section is still ahead
                            if (section.Index != position.TrackCircuitSectionIndex)
                            {
                                trainIsAhead = true;
                            }
                            // same section
                            else
                            {
                                trainAhead = section.TestTrainAhead(train.Train, position.Offset, position.Direction);
                                if (trainAhead.Count > 0 && section.CircuitType == TrackCircuitType.Normal) // do not end path on junction
                                {
                                    trainIsAhead = true;
                                }
                            }

                            if (trainIsAhead)
                            {
                                lastRouteIndex = routeIndex - 1;
                                lastReserved = lastRouteIndex >= 0 ? routePart[lastRouteIndex].TrackCircuitSection.Index : -1;
                                routeAvailable = false;
                                clearedDistanceM -= section.Length + offset; // correct length as this section was already added to total length
                            }
                        }

                        if (routeAvailable)
                        {
                            routeIndex++;
                            offset = 0.0f;

                            if (!section.CircuitState.OccupiedByThisTrain(train) &&
                                section.CircuitState.TrainReserved == null)
                            {
                                section.Reserve(train, routePart);
                            }

                            if (!furthestRouteCleared && section.EndSignals[routeElement.Direction] != null)
                            {
                                Signal endSignal = section.EndSignals[routeElement.Direction];
                                // check if signal enabled for other train - if so, keep in node control
                                if (endSignal.EnabledTrain == null || endSignal.EnabledTrain == train)
                                {
                                    if (routeIndex < routePart.Count)
                                    {
                                        train.Train.SwitchToSignalControl(section.EndSignals[routeElement.Direction]);
                                    }
                                }
                                furthestRouteCleared = true;
                            }

                            if (clearedDistanceM > (train.Train.MaxDistanceCheckedAhead))
                            {
                                endAuthority = EndAuthorityType.MaxDistance;
                                furthestRouteCleared = true;
                            }
                        }
                    }
                    // section is not available
                    else
                    {
                        lastRouteIndex = routeIndex - 1;
                        lastReserved = lastRouteIndex >= 0 ? routePart[lastRouteIndex].TrackCircuitSection.Index : -1;
                        routeAvailable = false;
                    }
                }
            }

            // if not cleared to max distance or looped, determine reason

            if (!furthestRouteCleared && lastRouteIndex > 0 && routePart[lastRouteIndex].TrackCircuitSection.Index >= 0 && endAuthority != EndAuthorityType.Loop)
            {

                routeElement = routePart[lastRouteIndex];
                section = routeElement.TrackCircuitSection;

                // end of track reached
                if (section.CircuitType == TrackCircuitType.EndOfTrack)
                {
                    endAuthority = EndAuthorityType.EndOfTrack;
                    furthestRouteCleared = true;
                }

                // end of path reached

                if (!furthestRouteCleared && lastRouteIndex > (routePart.Count - 1))
                {
                    endAuthority = EndAuthorityType.EndOfPath;
                    furthestRouteCleared = true;
                }
            }

            // check if next section is switch held against train
            if (!furthestRouteCleared && lastRouteIndex < (routePart.Count - 1))
            {
                TrackCircuitRouteElement nextElement = routePart[lastRouteIndex + 1];
                section = nextElement.TrackCircuitSection;
                if (section.CircuitType == TrackCircuitType.Junction ||
                    section.CircuitType == TrackCircuitType.Crossover)
                {
                    if (!section.IsAvailable(train))
                    {
                        // check if switch is set to required path - if so, do not classify as reserved switch even if it is reserved by another train

                        int jnIndex = routePart.GetRouteIndex(section.Index, 0);
                        bool jnAligned = false;
                        if (jnIndex < routePart.Count - 1)
                        {
                            if (routePart[jnIndex + 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Ahead, SignalLocation.NearEnd].Link ||
                                routePart[jnIndex + 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Ahead, SignalLocation.FarEnd].Link)
                            {
                                if (routePart[jnIndex - 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Reverse, SignalLocation.NearEnd].Link ||
                                    routePart[jnIndex - 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Reverse, SignalLocation.FarEnd].Link)
                                {
                                    jnAligned = true;
                                }
                            }
                            else if (routePart[jnIndex + 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Reverse, SignalLocation.NearEnd].Link ||
                                routePart[jnIndex + 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Reverse, SignalLocation.FarEnd].Link)
                            {
                                if (routePart[jnIndex - 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Ahead, SignalLocation.NearEnd].Link ||
                                    routePart[jnIndex - 1].TrackCircuitSection.Index == section.ActivePins[TrackDirection.Ahead, SignalLocation.FarEnd].Link)
                                {
                                    jnAligned = true;
                                }
                            }
                        }

                        // switch is not properly set, so it blocks the path
                        if (!jnAligned)
                        {
                            endAuthority = EndAuthorityType.ReservedSwitch;
                            furthestRouteCleared = true;
                        }
                    }
                }
            }

            // check if next section is occupied by stationary train or train moving in similar direction
            // if so calculate distance to end of train
            // only allowed for NORMAL sections and if not looped
            if (!furthestRouteCleared && lastRouteIndex < (routePart.Count - 1) && endAuthority != EndAuthorityType.Loop)
            {
                TrackCircuitRouteElement nextElement = routePart[lastRouteIndex + 1];
                TrackDirection reqDirection = nextElement.Direction;
                TrackDirection revDirection = nextElement.Direction.Reverse();

                section = nextElement.TrackCircuitSection;

                if (section.CircuitType == TrackCircuitType.Normal &&
                           section.CircuitState.OccupiedByOtherTrains(train))
                {
                    if (section.CircuitState.OccupiedByOtherTrains((Direction)revDirection, false, train))
                    {
                        endAuthority = EndAuthorityType.TrainAhead;
                    }
                    // check for train further ahead and determine distance to train
                    Dictionary<Train, float> trainAhead = section.TestTrainAhead(train.Train, offset, reqDirection);

                    if (trainAhead.Count > 0)
                    {
                        foreach (KeyValuePair<Train, float> thisTrainAhead in trainAhead)  // there is only one value
                        {
                            endAuthority = EndAuthorityType.TrainAhead;
                            clearedDistanceM += thisTrainAhead.Value;
                            furthestRouteCleared = true;
                        }
                    }
                }
                else if (section.GetSectionStateClearNode(train, routeElement.Direction, routePart))
                {
                    endAuthority = EndAuthorityType.EndOfAuthority;
                }
                else if (section.CircuitType == TrackCircuitType.Crossover || section.CircuitType == TrackCircuitType.Junction)
                {
                    // first not-available section is crossover or junction - treat as reserved switch
                    endAuthority = EndAuthorityType.ReservedSwitch;
                }
            }
            else if (routeIndex >= routePart.Count)
            {
                endAuthority = EndAuthorityType.EndOfAuthority;
            }

            // update train details
            train.Train.EndAuthorities[train.Direction].EndAuthorityType = endAuthority;
            train.Train.EndAuthorities[train.Direction].LastReservedSection = lastReserved;
            train.Train.EndAuthorities[train.Direction].Distance = clearedDistanceM;
        }

        /// <summary>
        /// Break down reserved route
        /// </summary>
        public void BreakDownRoute(int firstSectionIndex, Train.TrainRouted requiredTrain)
        {
            ArgumentNullException.ThrowIfNull(requiredTrain);

            if (firstSectionIndex < 0)
                return; // no route to break down

            TrackCircuitSection firstSection = TrackCircuitSection.TrackCircuitList[firstSectionIndex];
            Train.TrainRouted train = firstSection.CircuitState.TrainReserved;

            // if not reserved - no further route ahead
            if (train == null || train != requiredTrain)
            {
                return;   // section reserved for other train - stop action
            }

            // if occupied by train - skip actions and proceed to next section
            if (!firstSection.CircuitState.OccupiedByThisTrain(requiredTrain))
            {
                // unreserve first section
                firstSection.UnreserveTrain(train, true);
            }

            // check which direction to go
            TrackCircuitSection nextSection = null;
            TrackDirection nextDirection = TrackDirection.Ahead;

            foreach (TrackDirection direction in EnumExtension.GetValues<TrackDirection>())
            {
                foreach (SignalLocation pinLocation in EnumExtension.GetValues<SignalLocation>())
                {
                    int sectionIndex = firstSection.Pins[direction, pinLocation].Link;
                    if (sectionIndex > 0)
                    {
                        TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[sectionIndex];
                        if (section.CircuitState.TrainReserved != null && section.CircuitState.TrainReserved.Train == requiredTrain.Train)
                        {
                            nextSection = section;
                            nextDirection = firstSection.Pins[direction, pinLocation].Direction;
                        }
                    }
                }
            }

            // run back through all reserved sections
            while (nextSection != null)
            {
                nextSection.UnreserveTrain(requiredTrain, true);
                TrackCircuitSection section = nextSection;
                nextSection = null;
                TrackDirection currentDirection = nextDirection;

                // try to find next section using active links

                TrackCircuitSection trySection;
                foreach (SignalLocation pinLocation in EnumExtension.GetValues<SignalLocation>())
                {
                    int sectionIndex = section.ActivePins[currentDirection, pinLocation].Link;
                    if (sectionIndex > 0)
                    {
                        trySection = TrackCircuitSection.TrackCircuitList[sectionIndex];
                        if (trySection.CircuitState.TrainReserved != null && trySection.CircuitState.TrainReserved.Train == requiredTrain.Train)
                        {
                            nextSection = trySection;
                            nextDirection = section.ActivePins[currentDirection, pinLocation].Direction;
                        }
                    }
                }

                // not found, then try possible links
                foreach (SignalLocation pinLocation in EnumExtension.GetValues<SignalLocation>())
                {
                    int trySectionIndex = section.Pins[currentDirection, pinLocation].Link;
                    if (trySectionIndex > 0)
                    {
                        trySection = TrackCircuitSection.TrackCircuitList[trySectionIndex];
                        if (trySection.CircuitState.TrainReserved != null && trySection.CircuitState.TrainReserved.Train == requiredTrain.Train)
                        {
                            nextSection = trySection;
                            nextDirection = section.Pins[currentDirection, pinLocation].Direction;
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Break down reserved route using route list
        /// </summary>
        public void BreakDownRouteList(TrackCircuitPartialPathRoute requiredRoute, int firstRouteIndex, Train.TrainRouted requiredTrain)
        {
            ArgumentNullException.ThrowIfNull(requiredTrain);
            ArgumentNullException.ThrowIfNull(requiredRoute);

            for (int i = requiredRoute.Count - 1; i >= 0 && i >= firstRouteIndex; i--)
            {
                TrackCircuitSection section = requiredRoute[i].TrackCircuitSection;
                if (!section.CircuitState.OccupiedByThisTrain(requiredTrain.Train))
                {
                    section.RemoveTrain(requiredTrain.Train, true);
                }
                else
                {
                    section.EndSignals[requiredRoute[i].Direction]?.ResetSignal(false);
                }
            }
        }

        /// Build temp route for train
        /// <summary>
        /// Used for trains without path (eg stationary constists), manual operation
        /// </summary>
        public static TrackCircuitPartialPathRoute BuildTempRoute(Train train, int firstSectionIndex, float firstOffset, TrackDirection firstDirection,
                float routeLength, bool overrideManualSwitchState, bool autoAlign, bool stopAtFacingSignal)
        {
            bool honourManualSwitchState = !overrideManualSwitchState;
            List<int> sectionList = ScanRoute(train, firstSectionIndex, firstOffset, firstDirection,
                    true, routeLength, honourManualSwitchState, autoAlign, stopAtFacingSignal, false, true, false, false, false, false, false);
            TrackCircuitPartialPathRoute tempRoute = new TrackCircuitPartialPathRoute();
            int lastIndex = -1;

            foreach (int i in sectionList)
            {
                TrackDirection curDirection = i < 0 ? TrackDirection.Reverse : TrackDirection.Ahead;
                int sectionIndex = i < 0 ? -i : i;
                TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[sectionIndex];

                TrackCircuitRouteElement thisElement = new TrackCircuitRouteElement(section, curDirection, lastIndex);
                tempRoute.Add(thisElement);
                lastIndex = sectionIndex;
            }

            // set pin references for junction sections
            for (int i = 0; i < tempRoute.Count - 1; i++) // do not process last element as next element is required
            {
                TrackCircuitRouteElement routeElement = tempRoute[i];
                TrackCircuitSection section = routeElement.TrackCircuitSection;

                if (section.CircuitType == TrackCircuitType.Junction)
                {
                    if (routeElement.OutPin[SignalLocation.NearEnd] == TrackDirection.Reverse) // facing switch
                    {
                        routeElement.OutPin[SignalLocation.FarEnd] = section.Pins[TrackDirection.Reverse, SignalLocation.NearEnd].Link == tempRoute[i + 1].TrackCircuitSection.Index ? TrackDirection.Ahead : TrackDirection.Reverse;
                    }
                }
            }

            return tempRoute;
        }

        /// <summary>
        /// Follow default route for train
        /// Use for :
        ///   - build temp list for trains without route (eg stat objects)
        ///   - build list for train under Manual control
        ///   - build list of sections when train slip backward
        ///   - search signal or speedpost ahead or at the rear of the train (either in facing or backward direction)
        ///
        /// Search ends :
        ///   - if required object is found
        ///   - if required length is covered
        ///   - if valid path only is requested and unreserved section is found (variable thisTrain required)
        ///   - end of track
        ///   - looped track
        ///   - re-enter in original route (for manual re-routing)
        ///
        /// Returned is list of sections, with positive no. indicating direction 0 and negative no. indicating direction 1
        /// If signal or speedpost is required, list will contain index of required item (>0 facing direction, <0 backing direction)
        /// </summary>
        public static List<int> ScanRoute(Train train, int firstSectionIndex, float firstOffset, TrackDirection firstDirection, bool forward,
                float routeLength, bool honourManualSwitch, bool autoAlign, bool stopAtFacingSignal, bool reservedOnly, bool returnSections,
                bool searchFacingSignal, bool searchBackwardSignal, bool searchFacingSpeedpost, bool searchBackwardSpeedpost,
                bool isFreight, bool considerSpeedReset = false, bool checkReenterOriginalRoute = false)
        {
            int sectionIndex = firstSectionIndex;

            int lastIndex = -2;   // set to values not encountered for pin links
            int thisIndex = sectionIndex;

            float offset = firstOffset;
            TrackDirection curDirection = firstDirection;
            TrackDirection nextDirection = curDirection;

            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[sectionIndex];

            float coveredLength = firstOffset;
            if (forward || (firstDirection == TrackDirection.Reverse && !forward))
            {
                coveredLength = section.Length - firstOffset;
            }

            bool endOfRoute = false;
            List<int> foundItems = new List<int>();
            List<int> foundObject = new List<int>();

            while (!endOfRoute)
            {
                // check looped
                int routedIndex = curDirection == 0 ? thisIndex : -thisIndex;
                if (foundItems.Contains(thisIndex) || foundItems.Contains(-thisIndex))
                {
                    break;
                }

                // add section
                foundItems.Add(routedIndex);

                // set length, pin index and opp direction

                TrackDirection oppDirection = curDirection.Reverse();

                TrackDirection outPinDirection = forward ? curDirection : oppDirection;
                TrackDirection inPinDirection = outPinDirection.Reverse();

                // check all conditions and objects as required
                if (stopAtFacingSignal && section.EndSignals[curDirection] != null)           // stop at facing signal
                {
                    endOfRoute = true;
                }

                // search facing speedpost
                if (searchFacingSpeedpost && section.CircuitItems.TrackCircuitSpeedPosts[curDirection].Count > 0)
                {
                    List<TrackCircuitSignalItem> itemList = section.CircuitItems.TrackCircuitSpeedPosts[curDirection];

                    if (forward)
                    {
                        for (int i = 0; i < itemList.Count && !endOfRoute; i++)
                        {
                            TrackCircuitSignalItem signalItem = itemList[i];

                            Signal thisSpeedpost = signalItem.Signal;
                            SpeedInfo speed_info = thisSpeedpost.SpeedLimit(SignalFunctionType.Speed);

                            if ((isFreight && speed_info.FreightSpeed > 0) || (!isFreight && speed_info.PassengerSpeed > 0))
                            {
                                if (signalItem.SignalLocation > offset)
                                {
                                    foundObject.Add(signalItem.Signal.Index);
                                    endOfRoute = true;
                                }
                            }
                        }
                    }
                    else
                    {
                        for (int i = itemList.Count - 1; i >= 0 && !endOfRoute; i--)
                        {
                            TrackCircuitSignalItem signalItem = itemList[i];

                            Signal speedpost = signalItem.Signal;
                            SpeedInfo speed_info = speedpost.SpeedLimit(SignalFunctionType.Speed);

                            if ((isFreight && speed_info.FreightSpeed > 0) || (!isFreight && speed_info.PassengerSpeed > 0))
                            {
                                if (offset == 0 || signalItem.SignalLocation < offset)
                                {
                                    foundObject.Add(signalItem.Signal.Index);
                                    endOfRoute = true;
                                }
                            }
                        }
                    }
                }

                if (searchFacingSignal && section.EndSignals[curDirection] != null)           // search facing signal
                {
                    foundObject.Add(section.EndSignals[curDirection].Index);
                    endOfRoute = true;
                }

                // search backward speedpost
                if (searchBackwardSpeedpost && section.CircuitItems.TrackCircuitSpeedPosts[oppDirection].Count > 0)
                {
                    List<TrackCircuitSignalItem> itemList = section.CircuitItems.TrackCircuitSpeedPosts[oppDirection];

                    if (forward)
                    {
                        for (int iObject = itemList.Count - 1; iObject >= 0 && !endOfRoute; iObject--)
                        {
                            TrackCircuitSignalItem signalItem = itemList[iObject];

                            Signal speedpost = signalItem.Signal;
                            SpeedInfo speed_info = speedpost.SpeedLimit(SignalFunctionType.Speed);
                            if (considerSpeedReset)
                            {
                                speed_info.Reset = speedpost.SignalSpeed(SignalFunctionType.Speed)?.Reset ?? speed_info.Reset;
                            }
                            if ((isFreight && speed_info.FreightSpeed > 0) || (!isFreight && speed_info.PassengerSpeed > 0) || speed_info.Reset)
                            {
                                if (signalItem.SignalLocation < section.Length - offset)
                                {
                                    endOfRoute = true;
                                    foundObject.Add(-(signalItem.Signal.Index));
                                }
                            }
                        }
                    }
                    else
                    {
                        for (int i = 0; i < itemList.Count - 1 && !endOfRoute; i++)
                        {
                            TrackCircuitSignalItem signalItem = itemList[i];

                            Signal speedpost = signalItem.Signal;
                            SpeedInfo speed_info = speedpost.SpeedLimit(SignalFunctionType.Speed);

                            if ((isFreight && speed_info.FreightSpeed > 0) || (!isFreight && speed_info.PassengerSpeed > 0))
                            {
                                if (offset == 0 || signalItem.SignalLocation > section.Length - offset)
                                {
                                    endOfRoute = true;
                                    foundObject.Add(-(signalItem.Signal.Index));
                                }
                            }
                        }
                    }
                }

                // move to next section
                // follow active links if set, otherwise default links (=0)
                int nextIndex = -1;
                switch (section.CircuitType)
                {
                    case TrackCircuitType.Crossover:
                        if (section.Pins[inPinDirection, SignalLocation.NearEnd].Link == lastIndex)
                        {
                            nextIndex = section.Pins[outPinDirection, SignalLocation.NearEnd].Link;
                            nextDirection = section.Pins[outPinDirection, SignalLocation.NearEnd].Direction;
                        }
                        else if (section.Pins[inPinDirection, SignalLocation.FarEnd].Link == lastIndex)
                        {
                            nextIndex = section.Pins[outPinDirection, SignalLocation.FarEnd].Link;
                            nextDirection = section.Pins[outPinDirection, SignalLocation.FarEnd].Direction;
                        }
                        break;
                    case TrackCircuitType.Junction:
                        if (checkReenterOriginalRoute)
                        {
#pragma warning disable CA1062 // Validate arguments of public methods
                            TrackCircuitPartialPathRoute originalSubpath = train.TCRoute.TCRouteSubpaths[train.TCRoute.OriginalSubpath];
#pragma warning restore CA1062 // Validate arguments of public methods
                            if (outPinDirection == 0)
                            {
                                // loop on original route to check if we are re-entering it
                                for (int routeIndex = 0; routeIndex < originalSubpath.Count; routeIndex++)
                                {
                                    if (thisIndex == originalSubpath[routeIndex].TrackCircuitSection.Index)
                                    // nice, we are returning into the original route
                                    {
                                        endOfRoute = true;
                                        break;
                                    }
                                }
                            }
                        }

                        if (section.ActivePins[outPinDirection, SignalLocation.NearEnd].Link > 0)
                        {
                            nextIndex = section.ActivePins[outPinDirection, SignalLocation.NearEnd].Link;
                            nextDirection = section.ActivePins[outPinDirection, SignalLocation.NearEnd].Direction;
                        }
                        else if (section.ActivePins[outPinDirection, SignalLocation.FarEnd].Link > 0)
                        {
                            nextIndex = section.ActivePins[outPinDirection, SignalLocation.FarEnd].Link;
                            nextDirection = section.ActivePins[outPinDirection, SignalLocation.FarEnd].Direction;
                        }
                        else if (honourManualSwitch && section.JunctionSetManual >= 0)
                        {
                            nextIndex = section.Pins[outPinDirection, (SignalLocation)section.JunctionSetManual].Link;
                            nextDirection = section.Pins[outPinDirection, (SignalLocation)section.JunctionSetManual].Direction;
                        }
                        else if (!reservedOnly)
                        {
                            nextIndex = section.Pins[outPinDirection, (SignalLocation)section.JunctionLastRoute].Link;
                            nextDirection = section.Pins[outPinDirection, (SignalLocation)section.JunctionLastRoute].Direction;
                        }
                        break;
                    case TrackCircuitType.EndOfTrack:
                        break;
                    default:
                        nextIndex = section.Pins[outPinDirection, SignalLocation.NearEnd].Link;
                        nextDirection = section.Pins[outPinDirection, SignalLocation.NearEnd].Direction;

                        TrackCircuitSection nextSection = TrackCircuitSection.TrackCircuitList[nextIndex];

                        // if next section is junction : check if locked against AI and if auto-alignment allowed
                        // switchable end of switch is always pin direction 1
                        if (nextSection.CircuitType == TrackCircuitType.Junction)
                        {
                            TrackDirection nextPinDirection = nextDirection.Reverse();
                            int nextPinIndex = nextSection.Pins[nextPinDirection, SignalLocation.NearEnd].Link == thisIndex ? 0 : 1;
                            if (nextPinDirection == TrackDirection.Reverse && nextSection.JunctionLastRoute != nextPinIndex)
                            {
                                //TODO 20201027 to be verified, nextSection.AILock had never been set, thus removed
                                //if (nextSection.AILock && thisTrain != null && (thisTrain.TrainType == Train.TRAINTYPE.AI
                                //    || thisTrain.TrainType == Train.TRAINTYPE.AI_PLAYERHOSTING))
                                //{
                                //    endOfRoute = true;
                                //}

                                if (!autoAlign)
                                {
                                    endOfRoute = true;
                                }
                            }
                        }
                        break;
                }

                if (nextIndex < 0)
                {
                    endOfRoute = true;
                }
                else
                {
                    lastIndex = thisIndex;
                    thisIndex = nextIndex;
                    section = TrackCircuitSection.TrackCircuitList[thisIndex];
                    curDirection = forward ? nextDirection : nextDirection.Reverse();
                    oppDirection = curDirection.Reverse();

                    if (searchBackwardSignal && section.EndSignals[oppDirection] != null)
                    {
                        endOfRoute = true;
                        foundObject.Add(-(section.EndSignals[oppDirection].Index));
                    }
                }

                if (!endOfRoute)
                {
                    offset = 0.0f;

                    if (train != null && reservedOnly)
                    {
                        TrackCircuitState state = section.CircuitState;

                        if (!state.OccupationState.ContainsTrain(train) &&
                            (state.TrainReserved != null && state.TrainReserved.Train != train))
                        {
                            endOfRoute = true;
                        }
                    }
                }

                if (!endOfRoute && routeLength > 0)
                {
                    endOfRoute = (coveredLength > routeLength);
                    coveredLength += section.Length;
                }

            }

            return returnSections ? foundItems : foundObject;
        }

        /// <summary>
        /// Process Platforms
        /// </summary>
        private void ProcessPlatforms(Dictionary<int, int> platformList, ConcurrentDictionary<int, uint> platformSidesList)
        {
            foreach (KeyValuePair<int, int> platformIndex in platformList)
            {

                // get platform item

                int index = platformIndex.Key;

                FreeTrainSimulator.Models.Track.TrackItemBase trackItem = trackDatabase.TrackItems[index];

                // Extract unified platform data from PlatformTrackItem or SidingTrackItem
                float sectionDistance;
                int linkedId;
                string stationName;
                uint platformFlags;
                int minWaitingTime;
                int passengersWaiting;

                switch (trackItem)
                {
                    case PlatformTrackItem p:
                        sectionDistance = p.SectionDistance;
                        linkedId = p.LinkedPlatformItem;
                        stationName = p.StationName;
                        platformFlags = p.PlatformFlags;
                        minWaitingTime = p.MinWaitingTime;
                        passengersWaiting = p.PassengersWaiting;
                        break;
                    case SidingTrackItem s:
                        sectionDistance = s.SectionDistance;
                        linkedId = s.LinkedSidingItem;
                        stationName = s.SidingName;
                        platformFlags = s.SidingFlags;
                        minWaitingTime = 0;
                        passengersWaiting = 0;
                        break;
                    default:
                        Trace.TraceWarning($"Platform list entry {index} references unexpected track item type {trackItem?.GetType().Name}");
                        continue;
                }

                int nodeIndex = platformIndex.Value;

                if (!NodeCrossReferences.TryGetValue(nodeIndex, out TrackCircuitCrossReferences nodeCrossRefs) || nodeCrossRefs.Count == 0)
                {
                    Trace.TraceWarning($"No cross-references found for platform {index} node {nodeIndex}");
                    continue;
                }

                // check if entry already created for related entry
                int relatedIndex = linkedId;

                PlatformDetails platformDetails;
                SignalLocation refIndex;
                bool splitPlatform = false;

                // get related platform details
                if (PlatformXRefList.TryGetValue(relatedIndex, out int platformDetailsIndex))
                {
                    platformDetails = PlatformDetailsList[platformDetailsIndex];
                    PlatformXRefList.Add(index, platformDetailsIndex);
                    refIndex = SignalLocation.FarEnd;
                }
                // create new platform details
                else
                {
                    platformDetails = new PlatformDetails(index);
                    PlatformDetailsList.Add(platformDetails);
                    platformDetailsIndex = PlatformDetailsList.Count - 1;
                    PlatformXRefList.Add(index, platformDetailsIndex);
                    refIndex = SignalLocation.NearEnd;
                }

                // set station reference
                if (StationXRefList.TryGetValue(stationName, out List<int> crossRefList))
                {
                    crossRefList.Add(platformDetailsIndex);
                }
                else
                {
                    crossRefList = new List<int>
                    {
                        platformDetailsIndex
                    };
                    StationXRefList.Add(stationName, crossRefList);
                }

                // get tracksection

                int sectionIndex = -1;
                int crossrefIndex = -1;

                for (int iXRef = nodeCrossRefs.Count - 1; iXRef >= 0 && sectionIndex < 0; iXRef--)
                {
                    if (sectionDistance <
                     (nodeCrossRefs[iXRef].OffsetLength[TrackDirection.Reverse] + nodeCrossRefs[iXRef].Length))
                    {
                        sectionIndex = nodeCrossRefs[iXRef].Index;
                        crossrefIndex = iXRef;
                    }
                }

                if (sectionIndex < 0)
                {
                    Trace.TraceInformation("Cannot locate TCSection for platform {0}", index);
                    sectionIndex = nodeCrossRefs[0].Index;
                    crossrefIndex = 0;
                }

                // if first entry, set tracksection

                if (refIndex == SignalLocation.NearEnd)
                {
                    platformDetails.TCSectionIndex.Add(sectionIndex);
                }
                // if second entry, test if equal - if not, build list
                else
                {
                    if (sectionIndex != platformDetails.TCSectionIndex[0])
                    {
                        int firstXRef = -1;
                        for (int i = nodeCrossRefs.Count - 1; i >= 0 && firstXRef < 0; i--)
                        {
                            if (nodeCrossRefs[i].Index == platformDetails.TCSectionIndex[0])
                            {
                                firstXRef = i;
                            }
                        }

                        if (firstXRef < 0)  // platform is split by junction !!!
                        {
                            ResolveSplitPlatform(platformDetails, sectionIndex, sectionDistance, trackItem.Location, nodeIndex);
                            splitPlatform = true;
                            Trace.TraceInformation("Platform split by junction at " + platformDetails.Name);
                        }
                        else if (crossrefIndex < firstXRef)
                        {
                            platformDetails.TCSectionIndex.Clear();
                            for (int iXRef = crossrefIndex; iXRef <= firstXRef; iXRef++)
                            {
                                platformDetails.TCSectionIndex.Add(nodeCrossRefs[iXRef].Index);
                            }
                        }
                        else
                        {
                            platformDetails.TCSectionIndex.Clear();
                            for (int iXRef = firstXRef; iXRef <= crossrefIndex; iXRef++)
                            {
                                platformDetails.TCSectionIndex.Add(nodeCrossRefs[iXRef].Index);
                            }
                        }
                    }
                }

                // set details (if not split platform)
                if (!splitPlatform)
                {
                    TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[sectionIndex];

                    platformDetails.PlatformReference[refIndex] = index;
                    platformDetails.NodeOffset[refIndex] = sectionDistance;
                    platformDetails.TrackCircuitOffset[refIndex, TrackDirection.Reverse] = sectionDistance - section.OffsetLength[SignalLocation.FarEnd];
                    platformDetails.TrackCircuitOffset[refIndex.Reverse(), TrackDirection.Ahead] = section.Length - platformDetails.TrackCircuitOffset[refIndex, TrackDirection.Reverse];
                    if (platformFlags == 0xFFFF0000)
                        platformDetails.PlatformFrontUiD = index;        // used to define 
                }

                if (refIndex == 0)
                {
                    platformDetails.Name = stationName;
                    platformDetails.MinWaitingTime = minWaitingTime;
                    platformDetails.NumPassengersWaiting = passengersWaiting;
                }
                else if (!splitPlatform)
                {
                    platformDetails.Length = Math.Abs(platformDetails.NodeOffset[SignalLocation.FarEnd] - platformDetails.NodeOffset[SignalLocation.NearEnd]);
                }

                if (platformSidesList.TryGetValue(index, out uint platformData))
                {
                    if (((uint)Formats.Msts.PlatformData.PlatformLeft & platformData) == (uint)Formats.Msts.PlatformData.PlatformLeft)
                        platformDetails.PlatformSide |= PlatformDetails.PlatformSides.Left;
                    if (((uint)Formats.Msts.PlatformData.PlatformRight & platformData) == (uint)Formats.Msts.PlatformData.PlatformRight)
                        platformDetails.PlatformSide |= PlatformDetails.PlatformSides.Right;
                }

                // check if direction correct, else swap 0 - 1 entries for offsets etc.
                if (refIndex == SignalLocation.FarEnd && platformDetails.NodeOffset[SignalLocation.FarEnd] < platformDetails.NodeOffset[SignalLocation.NearEnd] && !splitPlatform)
                {
                    float tf = platformDetails.NodeOffset[0];
                    platformDetails.NodeOffset[SignalLocation.NearEnd] = platformDetails.NodeOffset[SignalLocation.FarEnd];
                    platformDetails.NodeOffset[SignalLocation.FarEnd] = tf;

                    foreach (SignalLocation location in EnumExtension.GetValues<SignalLocation>())
                    {
                        tf = platformDetails.TrackCircuitOffset[location, TrackDirection.Ahead];
                        platformDetails.TrackCircuitOffset[location, TrackDirection.Ahead] = platformDetails.TrackCircuitOffset[location, TrackDirection.Reverse];
                        platformDetails.TrackCircuitOffset[location, TrackDirection.Reverse] = tf;
                    }
                }

                // search for end signals
                int platformOriginalIndex = TrackCircuitSection.TrackCircuitList[platformDetails.TCSectionIndex[0]].OriginalIndex;
                if (!NodeCrossReferences.TryGetValue(platformOriginalIndex, out TrackCircuitCrossReferences platformNodeCrossRefs))
                    platformNodeCrossRefs = nodeCrossRefs;

                if (refIndex == SignalLocation.FarEnd)
                {
                    float distToSignal = 0.0f;
                    float offset = platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Ahead];
                    int lastSection = platformDetails.TCSectionIndex[^1];
                    int lastSectionXRef = -1;

                    for (int i = 0; i < platformNodeCrossRefs.Count; i++)
                    {
                        if (lastSection == platformNodeCrossRefs[i].Index)
                        {
                            lastSectionXRef = i;
                            break;
                        }
                    }

                    for (int i = lastSectionXRef; i < platformNodeCrossRefs.Count; i++)
                    {
                        TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[platformNodeCrossRefs[i].Index];

                        distToSignal += section.Length - offset;
                        offset = 0.0f;

                        if (section.EndSignals[TrackDirection.Ahead] != null)
                        {
                            // end signal is always valid in timetable mode
                            if (Simulator.Instance.TimetableMode || distToSignal <= 150)
                            {
                                platformDetails.EndSignals[TrackDirection.Ahead] = section.EndSignals[TrackDirection.Ahead].Index;
                                platformDetails.DistanceToSignals[TrackDirection.Ahead] = distToSignal;
                            }
                            // end signal is only valid if it has no fixed route in activity mode
                            else
                            {
                                float? approachControlLimitPositionM = null;
                                if (distToSignal > 150)
                                {
                                    foreach (SignalHead signalHead in section.EndSignals[TrackDirection.Ahead].SignalHeads)
                                    {
                                        if (signalHead.ApproachControlLimitPositionM != null)
                                            approachControlLimitPositionM = signalHead.ApproachControlLimitPositionM;
                                    }
                                }
                                if (!section.EndSignals[TrackDirection.Ahead].FixedRoute && !(approachControlLimitPositionM != null && (float)approachControlLimitPositionM < distToSignal + 100))
                                {
                                    platformDetails.EndSignals[TrackDirection.Ahead] = section.EndSignals[TrackDirection.Ahead].Index;
                                    platformDetails.DistanceToSignals[TrackDirection.Ahead] = distToSignal;
                                }
                            }
                            break;
                        }
                    }

                    distToSignal = 0.0f;
                    offset = platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Reverse];
                    int firstSection = platformDetails.TCSectionIndex[0];
                    int firstSectionXRef = lastSectionXRef;

                    if (lastSection != firstSection)
                    {
                        for (int iXRef = 0; iXRef < platformNodeCrossRefs.Count; iXRef++)
                        {
                            if (firstSection == platformNodeCrossRefs[iXRef].Index)
                            {
                                firstSectionXRef = iXRef;
                                break;
                            }
                        }
                    }

                    for (int iXRef = firstSectionXRef; iXRef >= 0; iXRef--)
                    {
                        TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[platformNodeCrossRefs[iXRef].Index];

                        distToSignal += section.Length - offset;
                        offset = 0.0f;

                        if (section.EndSignals[TrackDirection.Reverse] != null)
                        {
                            if (Simulator.Instance.TimetableMode || distToSignal <= 150)
                            {
                                platformDetails.EndSignals[TrackDirection.Reverse] = section.EndSignals[TrackDirection.Reverse].Index;
                                platformDetails.DistanceToSignals[TrackDirection.Reverse] = distToSignal;
                            }
                            else
                            {
                                float? approachControlLimitPositionM = null;
                                if (distToSignal > 150)
                                {
                                    foreach (SignalHead signalHead in section.EndSignals[TrackDirection.Reverse].SignalHeads)
                                    {
                                        if (signalHead.ApproachControlLimitPositionM != null)
                                            approachControlLimitPositionM = signalHead.ApproachControlLimitPositionM;
                                    }
                                }
                                if (!section.EndSignals[TrackDirection.Reverse].FixedRoute && !(approachControlLimitPositionM != null && (float)approachControlLimitPositionM < distToSignal + 100))
                                {
                                    platformDetails.EndSignals[TrackDirection.Reverse] = section.EndSignals[TrackDirection.Reverse].Index;
                                    platformDetails.DistanceToSignals[TrackDirection.Reverse] = distToSignal;
                                }
                            }
                            break;
                        }

                    }
                }

                // set section crossreference
                if (refIndex == SignalLocation.FarEnd)
                {
                    foreach (int i in platformDetails.TCSectionIndex)
                    {
                        TrackCircuitSection thisSection = TrackCircuitSection.TrackCircuitList[i];
                        thisSection.PlatformIndices.Add(platformDetailsIndex);
                    }
                }
            }

            // Override .tdb NumPassengersWaiting info with .act NumPassengersWaiting info if any available
            int overriddenPlatformDetailsIndex;
            foreach (Formats.Msts.Models.PlatformData platformData in Simulator.Instance.ActivityFile?.Activity.PlatformWaitingPassengers ?? Enumerable.Empty<Formats.Msts.Models.PlatformData>())
            {
                overriddenPlatformDetailsIndex = PlatformDetailsList.FindIndex(platformDetails => (platformDetails.PlatformReference[SignalLocation.NearEnd] == platformData.ID) || (platformDetails.PlatformReference[SignalLocation.FarEnd] == platformData.ID));
                if (overriddenPlatformDetailsIndex >= 0)
                    PlatformDetailsList[overriddenPlatformDetailsIndex].NumPassengersWaiting = platformData.PassengerCount;
                else
                    Trace.TraceWarning("Platform referenced in .act file with TrItemId {0} not present in .tdb file ", platformData.ID);
            }
        }// ProcessPlatforms

        /// <summary>
        /// Resolve split platforms
        /// </summary>
        private void ResolveSplitPlatform(PlatformDetails platformDetails, int secondSectionIndex, float secondSectionDistance, in WorldLocation secondPlatformLocation, int secondNodeIndex)
        {
            // get all positions related to tile of first platform item
            FreeTrainSimulator.Models.Track.TrackItemBase firstPlatformItem = trackDatabase.TrackItems[platformDetails.PlatformReference[SignalLocation.NearEnd]];
            float firstSectionDistance = firstPlatformItem.SectionDistance;

            int firstSectionIndex = platformDetails.TCSectionIndex[0];
            TrackCircuitSection thisSection = TrackCircuitSection.TrackCircuitList[firstSectionIndex];
            int firstNodeIndex = thisSection.OriginalIndex;
            VectorNode firstNode = trackDatabase.TrackNodes[firstNodeIndex] as VectorNode;
            TrackCircuitCrossReferences firstNodeCrossRefs = NodeCrossReferences[firstNodeIndex];

            VectorNode secondNode = trackDatabase.TrackNodes[secondNodeIndex] as VectorNode;
            TrackCircuitCrossReferences secondNodeCrossRefs = NodeCrossReferences[secondNodeIndex];

            // first platform
            int TileX1 = firstPlatformItem.Location.TileX;
            int TileZ1 = firstPlatformItem.Location.TileZ;
            float X1 = firstPlatformItem.Location.Location.X;
            float Z1 = firstPlatformItem.Location.Location.Z;

            WorldLocation location1 = firstNode.VectorSections[0].Location;
            // start node position
            int TS1TileX = location1.TileX;
            int TS1TileZ = location1.TileZ;
            float TS1X = location1.Location.X;
            float TS1Z = location1.Location.Z;

            float TS1Xc = TS1X + (TS1TileX - TileX1) * 2048;
            float TS1Zc = TS1Z + (TS1TileZ - TileZ1) * 2048;

            // second platform
            int TileX2 = secondPlatformLocation.TileX;
            int TileZ2 = secondPlatformLocation.TileZ;
            float X2 = secondPlatformLocation.Location.X;
            float Z2 = secondPlatformLocation.Location.Z;

            float X2c = X2 + (TileX2 - TileX1) * 2048;
            float Z2c = Z2 + (TileZ2 - TileZ1) * 2048;

            WorldLocation location2 = secondNode.VectorSections[0].Location;
            int TS2TileX = location2.TileX;
            int TS2TileZ = location2.TileZ;
            float TS2X = location2.Location.X;
            float TS2Z = location2.Location.Z;

            float TS2Xc = TS2X + (TS2TileX - TileX1) * 2048;
            float TS2Zc = TS2Z + (TS2TileZ - TileZ1) * 2048;

            // determine if 2nd platform is towards end or begin of tracknode - use largest delta for check

            float dXplatform = X2c - X1;
            float dXnode = TS1Xc - X1;
            float dZplatform = Z2c - Z1;
            float dZnode = TS1Zc - Z1;

            float dplatform = Math.Abs(dXplatform) > Math.Abs(dZplatform) ? dXplatform : dZplatform;
            float dnode = Math.Abs(dXplatform) > Math.Abs(dXplatform) ? dXnode : dZnode;  // use same delta direction!

            // if towards begin : build list of sections from start

            List<int> platformSections = new List<int>();
            bool reqSectionFound = false;
            float totalLength1 = 0;
            int direction1 = 0;

            if (Math.Sign(dplatform) == Math.Sign(dnode))
            {
                for (int i = firstNodeCrossRefs.Count - 1; i >= 0 && !reqSectionFound; i--)
                {
                    int crossrefIndex = firstNodeCrossRefs[i].Index;
                    platformSections.Add(crossrefIndex);
                    totalLength1 += TrackCircuitSection.TrackCircuitList[crossrefIndex].Length;
                    reqSectionFound = (crossrefIndex == firstSectionIndex);
                }
                totalLength1 -= platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Ahead];  // correct for offset
            }
            else
            {
                for (int i = 0; i < firstNodeCrossRefs.Count && !reqSectionFound; i++)
                {
                    int crossrefIndex = firstNodeCrossRefs[i].Index;
                    platformSections.Add(crossrefIndex);
                    totalLength1 += TrackCircuitSection.TrackCircuitList[crossrefIndex].Length;
                    reqSectionFound = (crossrefIndex == firstSectionIndex);
                    direction1 = 1;
                }
                totalLength1 -= platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Reverse];  // correct for offset
            }

            // determine if 1st platform is towards end or begin of tracknode - use largest delta for check
            dXplatform = X1 - X2c;
            dXnode = TS2Xc - X2c;
            dZplatform = Z1 - Z2c;
            dZnode = TS2Zc - Z2c;

            dplatform = Math.Abs(dXplatform) > Math.Abs(dZplatform) ? dXplatform : dZplatform;
            dnode = Math.Abs(dXplatform) > Math.Abs(dXplatform) ? dXnode : dZnode;  // use same delta direction!

            // if towards begin : build list of sections from start

            List<int> platformSectionsStart = new List<int>();
            reqSectionFound = false;
            float totalLength2 = 0;
            int direction2 = 0;

            if (Math.Sign(dplatform) == Math.Sign(dnode))
            {
                for (int i = secondNodeCrossRefs.Count - 1; i >= 0 && !reqSectionFound; i--)
                {
                    int crossrefIndex = secondNodeCrossRefs[i].Index;
                    platformSectionsStart.Add(crossrefIndex);
                    totalLength2 += TrackCircuitSection.TrackCircuitList[crossrefIndex].Length;
                    reqSectionFound = (crossrefIndex == secondSectionIndex);
                }
                totalLength2 -= (TrackCircuitSection.TrackCircuitList[secondSectionIndex].Length - secondSectionDistance);
            }
            else
            {
                for (int i = 0; i < secondNodeCrossRefs.Count && !reqSectionFound; i++)
                {
                    int crossrefIndex = secondNodeCrossRefs[i].Index;
                    platformSectionsStart.Add(crossrefIndex);
                    totalLength2 += TrackCircuitSection.TrackCircuitList[crossrefIndex].Length;
                    reqSectionFound = (crossrefIndex == secondSectionIndex);
                    direction2 = 1;
                }
                totalLength2 -= secondSectionDistance; // correct for offset
            }

            // use largest part

            platformDetails.TCSectionIndex.Clear();

            if (totalLength1 > totalLength2)
            {
                foreach (int thisIndex in platformSections)
                {
                    platformDetails.TCSectionIndex.Add(thisIndex);
                }

                platformDetails.Length = totalLength1;

                if (direction1 == 0)
                {
                    platformDetails.NodeOffset[SignalLocation.NearEnd] = 0.0f;
                    platformDetails.NodeOffset[SignalLocation.FarEnd] = firstSectionDistance;
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] = TrackCircuitSection.TrackCircuitList[platformSections[^1]].Length - totalLength1;
                    for (int i = 0; i < platformSections.Count - 2; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] += TrackCircuitSection.TrackCircuitList[platformSections[i]].Length;
                    }
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Reverse] = 0.0f;
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Ahead] = TrackCircuitSection.TrackCircuitList[platformSections[0]].Length;
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Reverse] = firstSectionDistance;
                    for (int i = 0; i < platformSections.Count - 2; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] -= TrackCircuitSection.TrackCircuitList[platformSections[i]].Length;
                    }
                }
                else
                {
                    platformDetails.NodeOffset[SignalLocation.NearEnd] = firstSectionDistance;
                    platformDetails.NodeOffset[SignalLocation.FarEnd] = platformDetails.NodeOffset[SignalLocation.NearEnd] + totalLength1;
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] = 0.0f;
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Reverse] = TrackCircuitSection.TrackCircuitList[platformSections[0]].Length - totalLength1;
                    for (int i = 1; i < platformSections.Count - 1; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] += TrackCircuitSection.TrackCircuitList[platformSections[i]].Length;
                    }
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Ahead] = totalLength1;
                    for (int i = 1; i < platformSections.Count - 1; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] -= TrackCircuitSection.TrackCircuitList[platformSections[i]].Length;
                    }
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Reverse] = TrackCircuitSection.TrackCircuitList[platformSections[^1]].Length;
                }
            }
            else
            {
                platformDetails.TCSectionIndex.AddRange(platformSectionsStart);
                platformDetails.Length = totalLength2;

                if (direction2 == 0)
                {
                    platformDetails.NodeOffset[SignalLocation.NearEnd] = 0.0f;
                    platformDetails.NodeOffset[SignalLocation.FarEnd] = secondSectionDistance;
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] = TrackCircuitSection.TrackCircuitList[platformSectionsStart.Count - 1].Length - totalLength2;
                    for (int i = 0; i < platformSectionsStart.Count - 2; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] += TrackCircuitSection.TrackCircuitList[platformSectionsStart[i]].Length;
                    }
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Reverse] = 0.0f;
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Ahead] = TrackCircuitSection.TrackCircuitList[platformSectionsStart[0]].Length;
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Reverse] = secondSectionDistance;
                    for (int i = 0; i < platformSectionsStart.Count - 2; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] -= TrackCircuitSection.TrackCircuitList[platformSectionsStart[i]].Length;
                    }
                }
                else
                {
                    platformDetails.NodeOffset[SignalLocation.NearEnd] = secondSectionDistance;
                    platformDetails.NodeOffset[SignalLocation.FarEnd] = platformDetails.NodeOffset[0] + totalLength2;
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] = 0.0f;
                    platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Reverse] = TrackCircuitSection.TrackCircuitList[platformSectionsStart[0]].Length - totalLength2;
                    for (int i = 1; i < platformSectionsStart.Count - 1; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] += TrackCircuitSection.TrackCircuitList[platformSectionsStart[i]].Length;
                    }
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Ahead] = totalLength2;
                    for (int i = 1; i < platformSectionsStart.Count - 1; i++)
                    {
                        platformDetails.TrackCircuitOffset[SignalLocation.NearEnd, TrackDirection.Ahead] -= TrackCircuitSection.TrackCircuitList[platformSectionsStart[i]].Length;
                    }
                    platformDetails.TrackCircuitOffset[SignalLocation.FarEnd, TrackDirection.Reverse] = TrackCircuitSection.TrackCircuitList[platformSectionsStart[^1]].Length;
                }
            }
        }

        /// <summary>
        /// Remove all deadlock path references for specified train
        /// </summary>
        public void RemoveDeadlockPathReferences(int trainNumber)
        {
            foreach (KeyValuePair<int, DeadlockInfo> deadlockElement in DeadlockInfoList)
            {
                DeadlockInfo deadlockInfo = deadlockElement.Value;
                if (deadlockInfo.TrainSubpathIndex.TryGetValue(trainNumber, out Dictionary<int, int> subpathRef))
                {
                    foreach (KeyValuePair<int, int> pathRef in subpathRef)
                    {
                        int routeIndex = pathRef.Value;
                        List<int> pathReferences = deadlockInfo.TrainReferences[routeIndex];
                        foreach (int pathReference in pathReferences)
                        {
                            deadlockInfo.AvailablePathList[pathReference].AllowedTrains.Remove(trainNumber);
                        }
                        deadlockInfo.TrainReferences.Remove(routeIndex);
                        deadlockInfo.TrainOwnPath.Remove(routeIndex);
                        deadlockInfo.TrainLengthFit.Remove(routeIndex);
                    }
                    deadlockInfo.TrainSubpathIndex.Remove(trainNumber);
                }
            }
        }

        //================================================================================================//
        /// <summary>
        /// Reallocate all deadlock path references for specified train when train forms new train
        /// </summary>
        public void ReallocateDeadlockPathReferences(int oldnumber, int newnumber)
        {
            foreach (KeyValuePair<int, DeadlockInfo> deadlockElement in DeadlockInfoList)
            {
                DeadlockInfo deadlockInfo = deadlockElement.Value;
                if (deadlockInfo.TrainSubpathIndex.TryGetValue(oldnumber, out Dictionary<int, int> subpathRef))
                {
                    foreach (KeyValuePair<int, int> pathRef in subpathRef)
                    {
                        int routeIndex = pathRef.Value;
                        List<int> pathReferences = deadlockInfo.TrainReferences[routeIndex];
                        foreach (int pathReference in pathReferences)
                        {
                            deadlockInfo.AvailablePathList[pathReference].AllowedTrains.Remove(oldnumber);
                            deadlockInfo.AvailablePathList[pathReference].AllowedTrains.Add(newnumber);
                        }
                    }
                    deadlockInfo.TrainSubpathIndex.Add(newnumber, subpathRef);
                    deadlockInfo.TrainSubpathIndex.Remove(oldnumber);
                }
            }
        }

        /// <summary>
        /// ProcessTunnels
        /// Process tunnel sections and add info to TrackCircuitSections
        /// </summary>
        private void ProcessTunnels()
        {
            int tunnelCount = 0;

            // loop through tracknodes
            foreach (TrackNodeBase node in trackDatabase.TrackNodes)
            {
                if (node is VectorNode vectorNode)
                {
                    bool inTunnel = false;
                    List<float[]> tunnelInfo = new List<float[]>();
                    List<int> tunnelPaths = new List<int>();
                    float[] lastTunnel = null;
                    float totalLength = 0f;
                    int numPaths = -1;

                    // loop through all sections in node
                    foreach (VectorSectionNode section in vectorNode.VectorSections)
                    {
                        if (!RuntimeDataResolver.Instance.TrackSections.TrackSections.TryGetValue(section.NodeIndex, out FreeTrainSimulator.Models.Track.TrackSection trackSection))
                            continue;  // missing track section

                        // check tunnel shape

                        bool tunnelShape = false;
                        int shapePaths = 0;

                        if (RuntimeDataResolver .Instance.TrackSections.TrackShapes.TryGetValue(section.ShapeIndex, out FreeTrainSimulator.Models.Track.TrackShape shape))
                        {
                            tunnelShape = shape.ShapeType == FreeTrainSimulator.Models.Track.ShapeType.Tunnel;
                            if (RuntimeDataResolver.Instance.TrackSections.TrackShapePaths.TryGetValue(section.ShapeIndex, out var sectionIndex))
                                shapePaths = sectionIndex.Length;
                        }

                        if (tunnelShape)
                        {
                            numPaths = numPaths < 0 ? shapePaths : Math.Min(numPaths, shapePaths);
                            if (inTunnel)
                            {
                                lastTunnel[1] += trackSection.Length;
                            }
                            else
                            {
                                lastTunnel = new float[2];
                                lastTunnel[0] = totalLength;
                                lastTunnel[1] = trackSection.Length;
                                inTunnel = true;
                            }
                        }
                        else if (inTunnel)
                        {
                            tunnelInfo.Add(lastTunnel);
                            tunnelPaths.Add(numPaths);
                            inTunnel = false;
                            numPaths = -1;
                        }
                        totalLength += trackSection.Length;
                    }

                    // add last tunnel item
                    if (inTunnel)
                    {
                        tunnelInfo.Add(lastTunnel);
                        tunnelPaths.Add(numPaths);
                    }

                    // add tunnel info to TrackCircuitSections
                    if (tunnelInfo.Count > 0 && NodeCrossReferences.TryGetValue(vectorNode.NodeIndex, out TrackCircuitCrossReferences tunnelCrossRefs))
                    {
                        tunnelCount += tunnelInfo.Count;
                        bool tcsInTunnel = false;
                        float[] tunnelData = tunnelInfo[0];
                        float processedLength = 0;

                        for (int i = tunnelCrossRefs.Count - 1; i >= 0; i--)
                        {
                            TrackCircuitSectionCrossReference crossRefSection = tunnelCrossRefs[i];
                            // forward direction
                            float sectionStartOffset = crossRefSection.OffsetLength[TrackDirection.Reverse];
                            float sectionLength = crossRefSection.Length;
                            TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[crossRefSection.Index];
                            float startOffset;

                            // if tunnel starts in TCS
                            while (tunnelData != null && tunnelData[0] <= (sectionStartOffset + sectionLength))
                            {
                                float tunnelStart = 0;
                                float sectionTunnelStart;

                                // if in tunnel, set start in tunnel and check end
                                if (tcsInTunnel)
                                {
                                    sectionTunnelStart = -1;
                                    startOffset = processedLength;
                                }
                                else
                                // else start new tunnel
                                {
                                    sectionTunnelStart = tunnelData[0] - sectionStartOffset;
                                    tunnelStart = sectionTunnelStart;
                                    startOffset = -1;
                                }

                                if ((sectionStartOffset + sectionLength) >= (tunnelData[0] + tunnelData[1]))  // tunnel end is in this section
                                {
                                    tcsInTunnel = false;
                                    processedLength = 0;

                                    section.AddTunnelData(new TunnelInfoData(tunnelPaths[0], sectionTunnelStart, tunnelStart + tunnelData[1] - processedLength, tunnelData[1] - processedLength, tunnelData[1], section.Length, startOffset));

                                    if (tunnelInfo.Count >= 2)
                                    {
                                        tunnelInfo.RemoveAt(0);
                                        tunnelData = tunnelInfo[0];
                                        tunnelPaths.RemoveAt(0);
                                    }
                                    else
                                    {
                                        tunnelData = null;
                                        break;  // no more tunnels to process
                                    }
                                }
                                else
                                {
                                    tcsInTunnel = true;
                                    processedLength += (sectionLength - tunnelStart);

                                    section.AddTunnelData(new TunnelInfoData(tunnelPaths[0], sectionTunnelStart, -1, sectionLength - tunnelStart, tunnelData[1], section.Length, startOffset));
                                    break;  // cannot add more tunnels to section
                                }
                            }
                        }
                    }
                }
            }

            Trace.TraceInformation($"[Migration] ProcessTunnels: {tunnelCount} tunnel segments processed using TrackDatabase.");
        }

        /// <summary>
        /// ProcessTroughs
        /// Process trough sections and add info to TrackCircuitSections
        /// </summary>
        private void ProcessTroughs()
        {
            int troughCount = 0;

            // loop through tracknodes
            foreach (VectorNode vectorNode in trackDatabase.VectorNodes)
            {
                bool overTrough = false;
                List<float[]> troughInfo = new List<float[]>();
                List<int> troughPaths = new List<int>();
                float[] lastTrough = null;
                float totalLength = 0f;
                int numPaths = -1;

                // loop through all sections in node
                foreach (VectorSectionNode section in vectorNode.VectorSections)
                {
                    if (!RuntimeDataResolver.Instance.TrackSections.TrackSections.TryGetValue(section.NodeIndex, out FreeTrainSimulator.Models.Track.TrackSection trackSection))
                        continue;  // missing track section

                    // check trough shape

                    bool troughShape = false;
                    int shapePaths = 0;

                    if (RuntimeDataResolver.Instance.TrackSections.TrackShapes.TryGetValue(section.ShapeIndex, out FreeTrainSimulator.Models.Track.TrackShape shape))
                    {
                        if (shape.FileName != null)
                        {
                            troughShape = shape.FileName.EndsWith("wtr.s", StringComparison.OrdinalIgnoreCase);
                            if (RuntimeDataResolver.Instance.TrackSections.TrackShapePaths.TryGetValue(section.ShapeIndex, out var sectionIndex))
                                shapePaths = sectionIndex.Length;
                        }
                    }

                    if (troughShape)
                    {
                        numPaths = numPaths < 0 ? shapePaths : Math.Min(numPaths, shapePaths);
                        if (overTrough)
                        {
                            lastTrough[1] += trackSection.Length;
                        }
                        else
                        {
                            lastTrough = new float[2];
                            lastTrough[0] = totalLength;
                            lastTrough[1] = trackSection.Length;
                            overTrough = true;
                        }
                    }
                    else if (overTrough)
                    {
                        troughInfo.Add(lastTrough);
                        troughPaths.Add(numPaths);
                        overTrough = false;
                        numPaths = -1;
                    }
                    totalLength += trackSection.Length;
                }

                // add last tunnel item
                if (overTrough)
                {
                    troughInfo.Add(lastTrough);
                    troughPaths.Add(numPaths);
                }

                // add tunnel info to TrackCircuitSections

                if (troughInfo.Count > 0 && NodeCrossReferences.TryGetValue(vectorNode.NodeIndex, out TrackCircuitCrossReferences troughCrossRefs))
                {
                    troughCount += troughInfo.Count;
                    bool sectionOverTrough = false;
                    float[] troughData = troughInfo[0];
                    float processedLength = 0;

                    for (int i = troughCrossRefs.Count - 1; i >= 0; i--)
                    {
                        TrackCircuitSectionCrossReference crossRefSection = troughCrossRefs[i];
                        // forward direction
                        float tcsStartOffset = crossRefSection.OffsetLength[TrackDirection.Reverse];
                        float tcsLength = crossRefSection.Length;
                        TrackCircuitSection section = TrackCircuitSection.TrackCircuitList[crossRefSection.Index];

                        // if trough starts in TCS
                        while (troughData != null && troughData[0] <= (tcsStartOffset + tcsLength))
                        {
                            float troughStart = 0;
                            float sectionTroughStart;
                            float startOffset;

                            // if in trough, set start in trough and check end
                            if (sectionOverTrough)
                            {
                                sectionTroughStart = -1;
                                startOffset = processedLength;
                            }
                            else
                            // else start new trough
                            {
                                sectionTroughStart = troughData[0] - tcsStartOffset;
                                troughStart = sectionTroughStart;
                                startOffset = -1;
                            }

                            if ((tcsStartOffset + tcsLength) >= (troughData[0] + troughData[1]))  // trough end is in this section
                            {
                                sectionOverTrough = false;
                                processedLength = 0;

                                section.AddTroughData(new TroughInfoData(sectionTroughStart, troughStart + troughData[1] - processedLength, troughData[1] - processedLength, troughData[1], section.Length, startOffset));

                                if (troughInfo.Count >= 2)
                                {
                                    troughInfo.RemoveAt(0);
                                    troughData = troughInfo[0];
                                    troughPaths.RemoveAt(0);
                                }
                                else
                                {
                                    troughData = null;
                                    break;  // no more troughs to process
                                }
                            }
                            else
                            {
                                sectionOverTrough = true;
                                processedLength += (tcsLength - troughStart);

                                section.AddTroughData(new TroughInfoData(sectionTroughStart, -1, tcsLength - troughStart, troughData[1], section.Length, startOffset));
                                break;  // cannot add more troughs to section
                            }
                        }
                    }
                }
            }

            Trace.TraceInformation($"[Migration] ProcessTroughs: {troughCount} trough segments processed using TrackDatabase.");
        }

        /// <summary>
        /// Find Train
        /// Find train in list using number, to restore reference after restore
        /// </summary>
        public static Train FindTrain(int number, List<Train> trains)
        {
            return trains?.Where(train => train.Number == number).FirstOrDefault();
        }

        /// <summary>
        /// Request set switch
        /// Manual request to set switch, either from train or direct from node
        /// </summary>
        public static bool RequestSetSwitch(Train train, Direction direction)
        {
            ArgumentNullException.ThrowIfNull(train);

            if (train.ControlMode != TrainControlMode.Manual && train.ControlMode != TrainControlMode.Explorer)
                return false;

            Simulator.Instance?.Log?.InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, nameof(RequestSetSwitch));
            return train.TryToggleRelativeSwitch(direction, static _ => true);
        }

        internal bool TryTogglePlayerSwitch(Train playerTrain, Direction? direction, int? junctionNodeIndex, Func<TrackCircuitSection, bool> authorize)
        {
            ArgumentNullException.ThrowIfNull(authorize);

            if (direction.HasValue)
                return playerTrain?.TryToggleRelativeSwitch(direction.Value, authorize) == true;

            TrackCircuitSection switchSection = junctionNodeIndex.HasValue ? GetJunctionSection(junctionNodeIndex.Value) : null;
            return switchSection?.CircuitType == TrackCircuitType.Junction && TryToggleDirectSwitch(switchSection, authorize);
        }

        public void RequestSetSwitch(int trackCircuitIndex)
        {
            TrackCircuitSection switchSection = TrackCircuitSection.TrackCircuitList[trackCircuitIndex];
            TryToggleDirectSwitch(switchSection, static _ =>
            {
                Simulator.Instance?.Log?.InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, nameof(RequestSetSwitch));
                return true;
            });
        }

        private bool TryToggleDirectSwitch(TrackCircuitSection switchSection, Func<TrackCircuitSection, bool> authorize)
        {
            Train.TrainRouted reservation = switchSection.CircuitState.TrainReserved;
            Train train = reservation?.Train;
            TrainControlMode? controlMode = train?.ControlMode;
            bool setPhysicalSwitch = !switchSection.CircuitState.Occupied() && train == null;
            if (!setPhysicalSwitch && controlMode != TrainControlMode.Manual && controlMode != TrainControlMode.Explorer)
                return false;

            int lastRoute = switchSection.JunctionLastRoute;
            if (!authorize(switchSection) || switchSection.JunctionLastRoute != lastRoute
                || !ReferenceEquals(switchSection.CircuitState.TrainReserved, reservation) || train?.ControlMode != controlMode
                || (setPhysicalSwitch && switchSection.CircuitState.Occupied()))
                return false;

            // Keep the manual setting even if the reserving train does not find the junction in its route.
            switchSection.JunctionSetManual = switchSection.JunctionLastRoute == 0 ? 1 : 0;
            if (setPhysicalSwitch)
                SetSwitch(switchSection.OriginalIndex, switchSection.JunctionSetManual, switchSection);
            else if (controlMode == TrainControlMode.Manual)
                train.ProcessRequestManualSetSwitch(switchSection.Index);
            else
                train.ProcessRequestExplorerSetSwitch(switchSection.Index);

            return true;
        }

        public bool RequestSetSwitch(IJunction junctionSection, SwitchState targetState)
        {
            ArgumentNullException.ThrowIfNull(junctionSection);

            TrackCircuitSection switchSection = junctionSection as TrackCircuitSection;
            bool switchReserved = (switchSection.CircuitState.SignalReserved >= 0 || switchSection.CircuitState.TrainClaimed.Count > 0);
            bool switchSet = false;

            // It must be possible to force a switch also in its present state, not only in the opposite state
            if (!MultiPlayerManager.IsServer() && switchReserved)
                return false;
            //this should not be enforced in MP, as a train may need to be allowed to go out of the station from the side line

            if (!switchSection.CircuitState.Occupied())
            {
                Simulator.Instance?.Log?.InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, nameof(RequestSetSwitch));
                if (!MultiPlayerManager.IsMultiPlayer())
                    Simulator.Instance?.Log?.MarkReplayHistoryUnavailable();
                switchSection.JunctionSetManual = targetState == SwitchState.SideRoute ? 1 - switchSection.JunctionDefaultRoute : switchSection.JunctionDefaultRoute;
                RuntimeDataResolver.Instance.TrackWorld.SwitchStates[switchSection.OriginalIndex] = switchSection.JunctionSetManual;
                switchSection.JunctionLastRoute = switchSection.JunctionSetManual;
                switchSet = true;

                if (!Simulator.Instance.TimetableMode)
                    switchSection.CircuitState.Forced = true;

                foreach (int i in switchSection.LinkedSignals ?? Enumerable.Empty<int>())
                {
                    Signals[i].Update();
                }

                foreach (Train train in Simulator.Instance.Trains)
                {
                    if (train.TrainType != TrainType.Static)
                    {
                        if (train.ControlMode != TrainControlMode.AutoNode && train.ControlMode != TrainControlMode.AutoSignal)
                            train.ProcessRequestExplorerSetSwitch(switchSection.Index);
                        else
                            train.ProcessRequestAutoSetSwitch(switchSection.Index);
                    }
                }
            }
            return switchSet;
        }

        //only used by MP to manually set a switch to a desired position
        public bool RequestSetSwitch(int junctionNodeIndex, SwitchState desiredState)
        {
            TrackCircuitSection switchSection = TrackCircuitSection.TrackCircuitList[NodeCrossReferences[junctionNodeIndex][0].Index];
            return RequestSetSwitch(switchSection, desiredState);
        }
    }
}
