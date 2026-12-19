// COPYRIGHT 2010, 2011, 2012, 2013, 2014, 2015, 2016 by the Open Rails project.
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

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Common.Xna;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Models;
using Orts.Formats.Msts.Parsers;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Multiplayer.Messaging;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;

namespace Orts.Simulation.World
{
    /// <summary>
    /// Reads file ORTSTurntables.dat and creates the instances of the turntables
    /// </summary>
    public class TransferTable : MovingTable
    {
        private readonly List<float> offsets = new List<float>();
        private bool verticalTransfer;

        public float Span { get; private set; } // horizontal or vertical
        public float CenterOffsetComponent => verticalTransfer ? CenterOffset.Y : CenterOffset.X;

        // Dynamic data
        public MidpointDirection MotionDirection { get; private set; }

        public float OffsetPos { get; set; } // Offset Position of animated part, to be compared with offset positions of endpoints
        public bool Connected { get; private set; } = true; // Transfertable is connected to a track
        public float TargetOffset { get; set; } //final target for Viewer;

        private int connectedTarget = -1; // index of trackend connected
        private bool saveConnected = true; // Transfertable is connected to a track

        internal int ConnectedTarget => connectedTarget;
        internal bool VerticalTransfer => verticalTransfer;

        internal void StopReplayTransfer()
        {
            MotionDirection = MidpointDirection.N;
            ContinuousMotion = false;
            GoToTarget = false;
            connectedTarget = -1;
        }

        internal TransferTable(STFReader stf)
        {
            string animation;
            Matrix location = Matrix.Identity;
            location.M44 = 100_000_000; //WorlPosition not yet defined, will be loaded when loading related tile;
            stf.MustMatch("(");
            stf.ParseBlock(new[] {
                new STFReader.TokenProcessor("wfile", () => {
                    WFile = stf.ReadStringBlock(null);
                    position = new WorldPosition(TileHelper.FromWorldFileName(WFile), location);
                }),
                new STFReader.TokenProcessor("uid", ()=>{ UID = stf.ReadIntBlock(-1); }),
                new STFReader.TokenProcessor("animation", ()=>{ animation = stf.ReadStringBlock(null);
                                                                Animations.Add(animation);}),
                new STFReader.TokenProcessor("verticaltransfer", ()=>{ verticalTransfer = stf.ReadBoolBlock(false);}),
                new STFReader.TokenProcessor("length", ()=>{ Length = stf.ReadFloatBlock(STFReader.Units.None , null);}),
                new STFReader.TokenProcessor("xoffset", ()=>{ offset.X = stf.ReadFloatBlock(STFReader.Units.None , null);}),
                new STFReader.TokenProcessor("zoffset", ()=>{ offset.Z = -stf.ReadFloatBlock(STFReader.Units.None , null);}),
                new STFReader.TokenProcessor("yoffset", ()=>{ offset.Y = stf.ReadFloatBlock(STFReader.Units.None , null);}),
                new STFReader.TokenProcessor("trackshapeindex", ()=>
                {
                    TrackShapeIndex = stf.ReadIntBlock(-1);
                    InitializeOffsetsAndTrackNodes();
                }),
             });
        }

        public override async ValueTask<MovingTableSaveState> Snapshot()
        {
            MovingTableSaveState result = await base.Snapshot().ConfigureAwait(false);
            return result with
            {
                MotionDirection = MotionDirection,
                Offset = OffsetPos,
                ForwardConnection = new ConnectionItem(Connected, saveConnected, connectedTarget),
                TargetOffset = TargetOffset,
            };
        }

        public override async ValueTask Restore([NotNull] MovingTableSaveState saveState)
        {
            await base.Restore(saveState).ConfigureAwait(false);
            MotionDirection = saveState.MotionDirection;
            OffsetPos = saveState.Offset;
            Connected = saveState.ForwardConnection.Connected;
            saveConnected = saveState.ForwardConnection.SaveStatus;
            connectedTarget = saveState.ForwardConnection.Target;
            TargetOffset = saveState.TargetOffset;
        }

        protected void InitializeOffsetsAndTrackNodes()
        {
            ImmutableArray<TrackShapePath> sectionIndex = RuntimeDataResolver.Instance.TrackSections.TrackShapePaths[TrackShapeIndex];
            int nSections = sectionIndex[0].TrackSections.Length;
            trackNodesIndex = new int[sectionIndex.Length];
            trackNodesOrientation = new bool[trackNodesIndex.Length];
            trackVectorSectionsIndex = new int[trackNodesIndex.Length];
            int i = 0;
            foreach (TrackShapePath sectionIdx in sectionIndex)
            {
                offsets.Add(verticalTransfer ? sectionIdx.ShapeOffset?.Offset.Y ?? 0 : sectionIdx.ShapeOffset?.Offset.X ?? 0);
                trackNodesIndex[i] = -1;
                trackVectorSectionsIndex[i] = -1;
                i++;
            }
            foreach (VectorNode tvn in RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.VectorNodes)
            {
                if (!tvn.VectorSections.IsDefaultOrEmpty)
                {
                    int trackVectorSection = -1;
                    for (int j = 0; j < tvn.VectorSections.Length; j++)
                    {
                        if (tvn.VectorSections[j].Tile == WorldPosition.Tile && tvn.VectorSections[j].WorldId == UID)
                        {
                            trackVectorSection = j;
                            break;
                        }
                    }
                    if (trackVectorSection >= 0)
                    {
                        if (tvn.VectorSections.Length > nSections)
                        {
                            i = tvn.VectorSections[trackVectorSection].Flag1 / 2;
                            trackNodesIndex[i] = tvn.NodeIndex;
                            trackVectorSectionsIndex[i] = trackVectorSection;
                            trackNodesOrientation[i] = tvn.VectorSections[trackVectorSection].Flag1 % 2 == 0;

                        }
                    }
                }
            }
            if (verticalTransfer)
            {
                OffsetPos = CenterOffset.Y;
                Span = sectionIndex[^1].ShapeOffset?.Offset.Y ?? 0 - sectionIndex[0].ShapeOffset?.Offset.Y ?? 0;
            }
            else
            {
                OffsetPos = CenterOffset.X;
                Span = sectionIndex[^1].ShapeOffset?.Offset.X ?? 0 - sectionIndex[0].ShapeOffset?.Offset.X ?? 0;
            }
        }

        /// <summary>
        /// Computes the nearest transfertable exit in the actual direction
        /// Returns the Y angle to be compared.
        /// </summary>
        public override void ComputeTarget(bool clockwise)
        {
            if (!ContinuousMotion)
                return;
            if (MultiPlayerManager.IsMultiPlayer())
            {
                MultiPlayerManager.Broadcast(new MovingTableMessage()
                {
                    MovingTableIndex = Simulator.Instance.MovingTables.IndexOf(Simulator.Instance.ActiveMovingTable),
                    MessageCode = MovingTableAction.GoToTarget,
                    Delta = OffsetPos,
                    MovingDirection = clockwise ? Rotation.Clockwise : Rotation.CounterClockwise
                });
            }
            RemotelyControlled = false;
            GeneralComputeTarget(clockwise);
        }

        public override void GeneralComputeTarget(bool clockwise)
        {
            if (!ContinuousMotion)
                return;
            ContinuousMotion = false;
            GoToTarget = false;
            MotionDirection = clockwise ? MidpointDirection.Forward : MidpointDirection.Reverse;
            float targetThreshold = RemotelyControlled ? 2.8f : 1.4f;

            float offsetTarget = (int)MotionDirection * targetThreshold;
            Connected = false;
            if (offsets.Count <= 0)
            {
                MotionDirection = MidpointDirection.N;
                connectedTarget = -1;
            }
            else
            {
                if (MotionDirection == MidpointDirection.Forward)
                {
                    for (int i = offsets.Count - 1; i >= 0; i--)
                    {
                        if (trackNodesIndex[i] != -1 && trackVectorSectionsIndex[i] != -1)
                        {
                            float offsetDiff = offsets[i] - OffsetPos;
                            if (offsetDiff < offsetTarget && offsetDiff >= 0)
                            {
                                connectedTarget = i;
                                break;
                            }
                            else if (offsetDiff < 0)
                            {
                                MotionDirection = MidpointDirection.N;
                                connectedTarget = -1;
                                break;
                            }
                        }
                    }
                }
                else if (MotionDirection == MidpointDirection.Reverse)
                {
                    for (int i = 0; i <= offsets.Count - 1; i++)
                    {
                        if (trackNodesIndex[i] != -1 && trackVectorSectionsIndex[i] != -1)
                        {
                            float offsetDiff = offsets[i] - OffsetPos;
                            if (offsetDiff > offsetTarget && offsetDiff <= 0)
                            {
                                connectedTarget = i;
                                break;
                            }
                            else if (offsetDiff > 0)
                            {
                                MotionDirection = MidpointDirection.N;
                                connectedTarget = -1;
                                break;
                            }
                        }
                    }
                }
            }
            RemotelyControlled = false;
        }

        /// <summary>
        /// Starts continuous movement
        /// </summary>
        public override void StartContinuous(bool clockwise)
        {
            if (TrainsOnMovingTable.Count == 1 && TrainsOnMovingTable[0].FrontOnBoard && TrainsOnMovingTable[0].BackOnBoard)
            {
                // Preparing for rotation
                Train train = TrainsOnMovingTable[0].Train;
                if (Math.Abs(train.SpeedMpS) > 0.1 || train.LeadLocomotiveIndex != -1 && (train.LeadLocomotive.ThrottlePercent >= 1 || train.TrainType != TrainType.Remote && !(train.LeadLocomotive.Direction == MidpointDirection.N
                 || Math.Abs(train.MUReverserPercent) <= 1)) || train.ControlMode != TrainControlMode.Manual && train.ControlMode != TrainControlMode.TurnTable &&
                 train.ControlMode != TrainControlMode.Explorer && train.ControlMode != TrainControlMode.Undefined)
                {
                    if (SendNotifications)
                        Simulator.Instance.Confirmer.Warning(Simulator.Catalog.GetString("Rotation can't start: check throttle, speed, direction and control mode"));
                    return;
                }
            }
            if (MultiPlayerManager.IsMultiPlayer())
            {
                MultiPlayerManager.Broadcast(new MovingTableMessage()
                {
                    MovingTableIndex = Simulator.Instance.MovingTables.IndexOf(Simulator.Instance.ActiveMovingTable),
                    MessageCode = MovingTableAction.StartingContinuous,
                    Delta = OffsetPos,
                    MovingDirection = clockwise ? Rotation.Clockwise : Rotation.CounterClockwise
                });
            }
            GeneralStartContinuous(clockwise);
        }

        public override void GeneralStartContinuous(bool clockwise)
        {
            if (TrainsOnMovingTable.Count > 1 || TrainsOnMovingTable.Count == 1 && TrainsOnMovingTable[0].FrontOnBoard ^ TrainsOnMovingTable[0].BackOnBoard)
            {
                MotionDirection = MidpointDirection.N;
                ContinuousMotion = false;
                Simulator.Instance.Confirmer.Warning(Simulator.Catalog.GetString("Train partially on transfertable, can't transfer"));
                return;
            }
            if (TrainsOnMovingTable.Count == 1 && TrainsOnMovingTable[0].FrontOnBoard && TrainsOnMovingTable[0].BackOnBoard)
            {
                // Preparing for transfer
                Train train = TrainsOnMovingTable[0].Train;
                if (train.ControlMode == TrainControlMode.Manual || train.ControlMode == TrainControlMode.Explorer || train.ControlMode == TrainControlMode.Undefined)
                {
                    saveConnected = Connected ^ !trackNodesOrientation[ConnectedTrackEnd];
                    Matrix invAnimationXNAMatrix = Matrix.Invert(animationXNAMatrix);
                    relativeCarPositions = new List<Matrix>();
                    foreach (TrainCar trainCar in train.Cars)
                    {
                        trainCar.UpdateWorldPosition(trainCar.WorldPosition.NormalizeTo(WorldPosition.Tile));
                        Matrix relativeCarPosition = Matrix.Multiply(trainCar.WorldPosition.XNAMatrix, invAnimationXNAMatrix);
                        relativeCarPositions.Add(relativeCarPosition);
                    }
                    Vector3 XNALocation = train.FrontLocation.Location;
                    XNALocation.Z = -XNALocation.Z;
                    Vector3 deltaFront = (train.FrontLocation.Tile - WorldPosition.Tile).TileVector();
                    XNALocation.X += deltaFront.X;
                    XNALocation.Z -= deltaFront.Z;
                    relativeFrontTravellerXNALocation = Vector3.Transform(XNALocation, invAnimationXNAMatrix);
                    XNALocation = train.RearLocation.Location;
                    XNALocation.Z = -XNALocation.Z;
                    Vector3 deltaRear = (train.RearLocation.Tile - WorldPosition.Tile).TileVector();
                    XNALocation.X += deltaRear.X;
                    XNALocation.Z -= deltaRear.Z;
                    relativeRearTravellerXNALocation = Vector3.Transform(XNALocation, invAnimationXNAMatrix);
                    train.ControlMode = TrainControlMode.TurnTable;
                }
                Simulator.Instance.Confirmer.Information(Simulator.Catalog.GetString("Transfertable starting transferring train"));
                // Computing position of cars relative to center of transfertable

            }
            MotionDirection = clockwise ? MidpointDirection.Forward : MidpointDirection.Reverse;
            ContinuousMotion = true;
        }

        public void ComputeCenter(in WorldPosition worldPosition)
        {
            Vector3 movingCenterOffset = CenterOffset;
            if (verticalTransfer)
                movingCenterOffset.Y = OffsetPos;
            else
                movingCenterOffset.X = OffsetPos;
            VectorExtension.Transform(movingCenterOffset, worldPosition.XNAMatrix, out Vector3 originCoordinates);
            position = worldPosition.SetTranslation(originCoordinates.X, originCoordinates.Y, originCoordinates.Z);
        }

        public void TransferTrain(Matrix animationXNAMatrix)
        {
            if ((MotionDirection != MidpointDirection.N || GoToTarget) && TrainsOnMovingTable.Count == 1 && TrainsOnMovingTable[0].FrontOnBoard &&
                TrainsOnMovingTable[0].BackOnBoard && TrainsOnMovingTable[0].Train.ControlMode == TrainControlMode.TurnTable)
            {
                // Move together also train
                int relativeCarPositions = 0;
                foreach (TrainCar traincar in TrainsOnMovingTable[0].Train.Cars)
                {
                    traincar.UpdateWorldPosition(new WorldPosition(traincar.WorldPosition.Tile, Matrix.Multiply(base.relativeCarPositions[relativeCarPositions], animationXNAMatrix)));
                    traincar.UpdateFreightAnimationDiscretePositions();
                    relativeCarPositions++;
                }
            }
        }

        public override void Update()
        {
            foreach (TrainOnMovingTable trainOnMovingTable in TrainsOnMovingTable)
            {
                if (trainOnMovingTable.FrontOnBoard ^ trainOnMovingTable.BackOnBoard)
                {
                    MotionDirection = MidpointDirection.N;
                    ContinuousMotion = false;
                    return;
                }
            }

            if (ContinuousMotion)
            {
                Connected = false;
                ConnectedTrackEnd = -1;
                GoToTarget = false;
            }
            else
            {
                if (MotionDirection != MidpointDirection.N)
                {
                    Connected = false;
                    if (connectedTarget != -1)
                    {
                        if (Math.Abs(offsets[connectedTarget] - OffsetPos) < 0.005)
                        {
                            Connected = true;
                            MotionDirection = MidpointDirection.N;
                            ConnectedTrackEnd = connectedTarget;
                            Simulator.Instance.Confirmer.Information(Simulator.Catalog.GetString("Transfertable connected"));
                            GoToTarget = true;
                            TargetOffset = offsets[connectedTarget];
                        }
                    }
                }
            }
        }

        /// <summary>
        /// TargetExactlyReached: if train on board, it can exit the turntable
        /// </summary>
        public void TargetExactlyReached()
        {
            Direction direction = saveConnected ^ !trackNodesOrientation[ConnectedTrackEnd] ? Direction.Forward : Direction.Backward;
            GoToTarget = false;
            if (TrainsOnMovingTable.Count == 1)
            {
                Train train = TrainsOnMovingTable[0].Train;
                if (train.ControlMode == TrainControlMode.TurnTable)
                    train.ReenterTrackSections(trackNodesIndex[ConnectedTrackEnd], finalFrontTravellerXNALocation, finalRearTravellerXNALocation, direction);
            }
        }

        /// <summary>
        /// CheckMovingTableAligned: checks if transfertable aligned with entering train
        /// </summary>
        public override bool CheckMovingTableAligned(Train train, bool forward)
        {
            ArgumentNullException.ThrowIfNull(train);
            return Connected && trackVectorSectionsIndex[ConnectedTrackEnd] != -1 && trackNodesIndex[ConnectedTrackEnd] != -1 &&
                (trackNodesIndex[ConnectedTrackEnd] == train.FrontTrackNodeIndex || trackNodesIndex[ConnectedTrackEnd] == train.RearTrackNodeIndex);
        }

        /// <summary>
        /// PerformUpdateActions: actions to be performed at every animation step
        /// </summary>
        public void PerformUpdateActions(Matrix absAnimationMatrix, in WorldPosition worldPosition)
        {
            TransferTrain(absAnimationMatrix);
            if (GoToTarget && TrainsOnMovingTable.Count == 1 && TrainsOnMovingTable[0].Train.ControlMode == TrainControlMode.TurnTable)
            {
                RecalculateTravellerXNALocations(absAnimationMatrix);
            }
            if (GoToTarget)
            {
                ComputeCenter(worldPosition);
                TargetExactlyReached();
            }
        }
    }

}
