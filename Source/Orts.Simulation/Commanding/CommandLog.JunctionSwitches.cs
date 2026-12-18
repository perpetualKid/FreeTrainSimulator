using System;
using System.IO;

using FreeTrainSimulator.Common;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Track;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public void ToggleRelativeJunction(Direction direction, Action beforeChange)
        {
            if (direction is not (Direction.Forward or Direction.Backward))
                throw new ArgumentOutOfRangeException(nameof(direction));
            ToggleJunction(direction, null, beforeChange);
        }

        public void ToggleSelectedJunction(int junctionNodeIndex, Action beforeChange)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(junctionNodeIndex);
            ToggleJunction(null, junctionNodeIndex, beforeChange);
        }

        private void ToggleJunction(Direction? direction, int? junctionNodeIndex, Action beforeChange)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            Train train = locomotive?.Train;
            if (train == null)
                return;

            JunctionSwitchRequest request = null;
            TrackCircuitSection switchedSection = null;
            double clockTime = 0;
            if (!Simulator.SignalEnvironment.TryTogglePlayerSwitch(train, direction, junctionNodeIndex, section =>
            {
                beforeChange();
                if (!ReferenceEquals(locomotive, Simulator.PlayerLocomotive) || !ReferenceEquals(train, locomotive.Train))
                    return false;
                if (ReplayOwnsInput)
                    TakeOverReplay();
                clockTime = Simulator.ClockTime;
                if ((!resumedFromSnapshot || PeriodicCommandJournalAcceptingInputs) && CanReplayJunctionSwitch(train, section, direction))
                {
                    switchedSection = section;
                    request = new JunctionSwitchRequest
                    {
                        JunctionNodeIndex = section.OriginalIndex,
                        CircuitIndex = section.Index,
                        TrainNumber = train.Number,
                        ControlMode = train.ControlMode,
                        RelativeDirection = direction,
                        ReservationDirection = section.CircuitState.TrainReserved?.Direction,
                        TargetRoute = 1 - section.JunctionLastRoute,
                    };
                }
                return true;
            }))
                return;

            bool supported = request?.PayloadValid() == true && switchedSection.JunctionLastRoute == request.TargetRoute;
            bool validClock = double.IsFinite(clockTime);
            CapturePeriodicCabInput(locomotive, supported && IsOriginalExploreLocomotive(locomotive), validClock,
                supported && validClock && PeriodicCommandJournalAcceptingInputs ? new JunctionSwitchInput(clockTime) { Request = request } : null,
                nameof(ToggleJunction));
            if (supported && validClock && !resumedFromSnapshot)
                RecordAppliedReplayEntry(new ReplayEntry<JunctionSwitchRequest>(clockTime, request));
            else
                MarkManualHistoryIncomplete();
        }

        private void ApplyReplayJunctionSwitch(JunctionSwitchRequest request)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            TrackCircuitSection switchedSection = null;
            if (request?.PayloadValid() != true || train == null || train.Number != request.TrainNumber || train.ControlMode != request.ControlMode
                || !Simulator.SignalEnvironment.TryTogglePlayerSwitch(train, request.RelativeDirection,
                    request.RelativeDirection.HasValue ? null : request.JunctionNodeIndex, section =>
                    {
                        switchedSection = section;
                        return CanReplayJunctionSwitch(train, section, request.RelativeDirection)
                        && section.OriginalIndex == request.JunctionNodeIndex && section.Index == request.CircuitIndex
                        && section.CircuitState.TrainReserved?.Direction == request.ReservationDirection
                        && section.JunctionLastRoute == 1 - request.TargetRoute;
                    }) || switchedSection.JunctionLastRoute != request.TargetRoute)
                throw new InvalidDataException("Junction switch replay does not match the recorded target, route, or authority.");
        }

        private bool CanReplayJunctionSwitch(Train train, TrackCircuitSection section, Direction? direction)
        {
            TrackCircuitState state = section.CircuitState;
            return ReferenceEquals(train, Simulator.OriginalPlayerTrain) && !MultiPlayerManager.IsMultiPlayer()
                && section.JunctionLastRoute is 0 or 1 && !state.Occupied() && state.SignalReserved < 0 && !state.Forced
                && state.TrainClaimed.Count == 0 && state.TrainPreReserved.Count == 0
                && (state.TrainReserved == null || (direction.HasValue && ReferenceEquals(state.TrainReserved.Train, train)));
        }
    }
}