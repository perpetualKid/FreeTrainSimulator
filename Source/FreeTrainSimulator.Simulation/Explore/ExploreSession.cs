using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Simulation.Commanding.Journaling;
using FreeTrainSimulator.Simulation.Commanding.Operations;

using MemoryPack;

namespace FreeTrainSimulator.Simulation.Explore
{
    /// <summary>Single-threaded, explicitly stepped Explore pilot.</summary>
    public sealed class ExploreSession
    {
        private readonly List<ExploreOperation> history = new List<ExploreOperation>();
        private readonly string railRevision;
        private readonly ExploreDriveRates rates;
        private readonly ExploreFormation formation;
        private readonly ImmutableArray<PathSectionInterval> path;
        private int pathSection;
        private TrackTraveller traveller;
        private TimeSpan clock;
        private DrivingControls controls;
        private double speed;
        private bool trackLimit;

        public ExploreStart Start { get; }
        public FormationModel Formation => formation?.Model;

        internal ExploreSession(SimulationRoute route, ExploreStart start, ExploreDriveRates pilotRates, ExploreFormation formation,
            ExploreRecording recording, PathModel pathModel, ImmutableArray<PathSectionInterval> path)
        {
            ArgumentNullException.ThrowIfNull(start);

            TrackWorld world = route.TrackWorld;
            rates = formation?.Rates ?? pilotRates;
            if (rates == null || !rates.Valid)
                throw new ArgumentException("Expected positive finite acceleration and braking rates.", nameof(pilotRates));

            if (world.TrackNodeByIndex(start.NodeIndex) is not VectorNode node || (uint)start.SectionIndex >= (uint)node.VectorSections.Length ||
                !world.SectionGeometry.TryGetValue(node.VectorSections[start.SectionIndex], out SectionGeometry geometry) ||
                !geometry.HasGeometry || !double.IsFinite(start.SectionOffset) || start.SectionOffset < 0 || start.SectionOffset > geometry.Length || start.Direction is not (TrackDirection.Ahead or TrackDirection.Reverse))
                throw new InvalidDataException("The Explore start does not identify a usable native rail position.");

            railRevision = ComputeRailRevision(route, pathModel, path);
            if (recording != null && !string.Equals(recording.RailRevision, railRevision, StringComparison.Ordinal))
                throw new InvalidDataException("The Explore recording was captured on different native rail definitions or path data.");
            if (recording != null && !string.Equals(recording.FormationRevision, formation?.Revision, StringComparison.Ordinal))
                throw new InvalidDataException("The Explore recording was captured on different native formation or vehicle data.");

            Start = start;
            this.formation = formation;
            this.path = path;
            traveller = TrackTraveller.InitializeTraveller(node, start.SectionIndex, start.SectionOffset, start.Direction);
            trackLimit = path.IsDefault && AtBlockedBoundary(traveller);
        }

        public ExploreState Observe() => new ExploreState
        {
            Clock = clock,
            Speed = speed,
            NodeIndex = traveller.TrackNodeIndex,
            SectionIndex = traveller.SectionIndex,
            SectionOffset = traveller.SectionOffset,
            Direction = traveller.Direction,
            Controls = controls,
            AtTrackLimit = trackLimit,
        };

        public ExploreRecording CaptureRecording() => new ExploreRecording
        {
            RailRevision = railRevision,
            Start = Start,
            FormationId = formation?.Model.Id,
            FormationRevision = formation?.Revision,
            PilotRates = formation == null ? rates : null,
            Operations = history.ToImmutableArray(),
        };

        public void ApplyControls(DrivingControls demand)
        {
            if (!demand.PayloadValid())
                throw new ArgumentOutOfRangeException(nameof(demand), "Traction and brake must be in [0, 1].");

            controls = demand;
            history.Add(new ExploreOperation { Clock = clock, Controls = demand });
        }

        public void Step(TimeSpan duration)
        {
            if (duration <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(duration), "A step must advance simulation time.");

            TimeSpan nextClock = clock + duration;
            if (!trackLimit)
            {
                double seconds = duration.TotalSeconds;
                double acceleration = controls.Brake > 0 ? -controls.Brake * rates.BrakeDeceleration : controls.Traction * rates.TractionAcceleration;
                double stoppingTime = acceleration < 0 ? speed / -acceleration : double.PositiveInfinity;
                double movingTime = Math.Min(seconds, stoppingTime);
                double nextSpeed = stoppingTime <= seconds ? 0 : speed + acceleration * movingTime;
                double distance = (speed * 0.5 + nextSpeed * 0.5) * movingTime;
                if (!double.IsFinite(nextSpeed) || !double.IsFinite(distance))
                    throw new InvalidOperationException("The Explore step produces non-finite movement.");

                if (distance > 0)
                {
                    if (path.IsDefault)
                    {
                        TrackTraveller destination = traveller.Move(distance, useDefaultSwitchRoutes: true, out double untraveledDistance);
                        trackLimit = untraveledDistance > 0 || AtBlockedBoundary(destination);
                        traveller = destination;
                    }
                    else
                    {
                        MoveAlongPath(distance);
                    }
                }
                speed = trackLimit ? 0 : nextSpeed;
            }
            history.Add(new ExploreOperation { Clock = clock, StepDuration = duration });
            clock = nextClock;
        }

        internal static TrackDirection DirectionOf(PathSectionInterval interval) => interval.StartOffset < interval.EndOffset ? TrackDirection.Ahead : TrackDirection.Reverse;

        private void MoveAlongPath(double remaining)
        {
            PathSectionInterval interval = path[pathSection];
            double offset = traveller.SectionOffset;
            while (true)
            {
                double available = Math.Abs(interval.EndOffset - offset);
                if (remaining < available)
                {
                    offset += DirectionOf(interval) == TrackDirection.Ahead ? remaining : -remaining;
                    break;
                }

                if (pathSection == path.Length - 1)
                {
                    offset = interval.EndOffset;
                    trackLimit = true;
                    break;
                }

                remaining -= available;
                interval = path[++pathSection];
                offset = interval.StartOffset;
            }
            traveller = TrackTraveller.InitializeTraveller((VectorNode)TrackWorld.Instance.TrackNodeByIndex(interval.NodeIndex),
                interval.SectionIndex, offset, DirectionOf(interval));
        }

        /// <summary>Apply a captured operation through the same execution path as a live host.</summary>
        public void Replay(ExploreOperation operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            if (operation.Clock != clock || operation.Controls.HasValue == operation.StepDuration.HasValue)
                throw new InvalidDataException("The operation does not match the current Explore replay boundary.");

            if (operation.Controls.HasValue)
                ApplyControls(operation.Controls.Value);
            else
                Step(operation.StepDuration.Value);
        }

        private static bool AtBlockedBoundary(TrackTraveller position)
        {
            bool atSectionBoundary = position.Direction == TrackDirection.Reverse ? position.SectionOffset == 0 : position.SectionOffset == TrackWorld.Instance.SectionLength(position.CurrentNode, position.SectionIndex);
            return atSectionBoundary && !position.AdvanceToNextSection(useDefaultSwitchRoutes: true).HasValue;
        }

        private static string ComputeRailRevision(SimulationRoute route, PathModel pathModel, ImmutableArray<PathSectionInterval> path)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                hash.AppendData(MemoryPackSerializer.Serialize(route.Route.Id));
                hash.AppendData(MemoryPackSerializer.Serialize(route.TrackWorld.TrackDatabase));
                hash.AppendData(MemoryPackSerializer.Serialize(route.TrackSections.TrackSections.OrderBy(section => section.Key).ToArray()));
                if (pathModel != null)
                {
                    hash.AppendData(MemoryPackSerializer.Serialize(pathModel));
                    hash.AppendData(MemoryPackSerializer.Serialize(path.Select(interval => (interval.NodeIndex,
                        interval.SectionIndex, interval.StartOffset, interval.EndOffset)).ToArray()));
                }
                return Convert.ToHexString(hash.GetHashAndReset());
            }
        }
    }
}