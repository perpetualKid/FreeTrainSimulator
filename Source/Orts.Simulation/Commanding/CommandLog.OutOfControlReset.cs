using System;
using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Signalling;

using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Signalling;
using Orts.Simulation.Track;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        public void RequestOutOfControlReset(Action beforeChange) => RequestOutOfControlReset(beforeChange, false);

        internal void RequestLegacyExploreReset(Action beforeChange) => RequestOutOfControlReset(beforeChange, true);

        private void RequestOutOfControlReset(Action beforeChange, bool legacyExploreKey)
        {
            ArgumentNullException.ThrowIfNull(beforeChange);
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (train?.ValidateOutOfControlReset() != true)
                return;

            beforeChange();
            if (!ReferenceEquals(Simulator.PlayerLocomotive, player) || !ReferenceEquals(player.Train, train)
                || !train.ValidateOutOfControlReset() || (legacyExploreKey && train.ModeBeforeOutOfControl != TrainControlMode.Explorer))
                return;

            if (!executingReplay && ReplayOwnsInput)
                TakeOverReplay();
            OutOfControlResetRequest request = new OutOfControlResetRequest()
            {
                TrainNumber = train.Number,
                LeadIndex = train.LeadLocomotiveIndex,
                LeadCarId = player.CarID,
                LeadStockPath = GetReplayStockPath(player),
                Reason = train.OutOfControlReason,
                ModeBeforeIncident = train.ModeBeforeOutOfControl,
                IncidentAssetIndex = train.OutOfControlAssetIndex,
                LegacyExploreKey = legacyExploreKey,
            };

            double clockTime = Simulator.ClockTime;
            bool valid = double.IsFinite(clockTime) && request.PayloadValid();
            byte[] boundary = PeriodicCommandJournalAcceptingInputs && commandJournalSelections != null && !periodicNativeClock.HasValue && valid ? CaptureOutOfControlResetBoundary(player, request) : null;
            if (!executingReplay)
            {
                CapturePeriodicCabInput(player, boundary != null, valid, boundary == null ? null : new OutOfControlResetInput
                {
                    ClockTime = clockTime,
                    Request = request,
                    BoundaryDigest = boundary.ToImmutableArray(),
                }, nameof(RequestOutOfControlReset));
            }
            bool canRecord = !resumedFromSnapshot && ReferenceEquals(train, Simulator.OriginalPlayerTrain) && ReferenceEquals(train.LeadLocomotive, player) && request.PayloadValid();
            ApplyOutOfControlReset(train, request);
            if (!canRecord)
                MarkReplayHistoryUnavailable();
            else
                RecordAppliedReplayEntry(new ReplayEntry<OutOfControlResetRequest>(clockTime, request));
        }

        private void ApplyReplayOutOfControlReset(OutOfControlResetRequest request)
        {
            MSTSLocomotive player = Simulator.PlayerLocomotive;
            Train train = player?.Train;
            if (!MatchesOutOfControlReset(player, request) || !train.ValidateOutOfControlReset())
                throw new InvalidDataException("Out-of-control reset replay does not match the recorded player train and incident.");

            ApplyOutOfControlReset(train, request);
        }

        private bool MatchesOutOfControlReset(MSTSLocomotive player, OutOfControlResetRequest request)
        {
            Train train = player?.Train;
            return request?.PayloadValid() == true && train != null && ReferenceEquals(train, Simulator.OriginalPlayerTrain)
                && ReferenceEquals(train.LeadLocomotive, player)
                && train.Number == request.TrainNumber && train.LeadLocomotiveIndex == request.LeadIndex
                && string.Equals(player.CarID, request.LeadCarId, StringComparison.Ordinal)
                && string.Equals(GetReplayStockPath(player), request.LeadStockPath, StringComparison.Ordinal)
                && train.OutOfControlReason == request.Reason && train.ModeBeforeOutOfControl == request.ModeBeforeIncident
                && train.OutOfControlAssetIndex == request.IncidentAssetIndex;
        }

        private void ApplyJournalOutOfControlReset(OutOfControlResetInput input)
        {
            MSTSLocomotive player = journalPlayback.ResolveController(Simulator);
            if (!HasRecordedJournalCadence || !input.PayloadValid() || !CaptureOutOfControlResetBoundary(player, input.Request).AsSpan().SequenceEqual(input.BoundaryDigest.AsSpan()))
                throw new InvalidDataException("Journal reset does not match the recorded forward Stop incident and Explore authority.");

            ApplyOutOfControlReset(player.Train, input.Request);
        }

        private byte[] CaptureOutOfControlResetBoundary(MSTSLocomotive player, OutOfControlResetRequest request)
        {
            if (!IsOriginalExploreLocomotive(player) || !MatchesOutOfControlReset(player, request) || request.Reason != OutOfControlReason.PassedAtDanger || request.ModeBeforeIncident != TrainControlMode.Explorer
                || !player.TrainControlSystem.BuiltInVigilance || player.TrainControlSystem.HasOverspeedMonitor || player.Train.ControlMode != TrainControlMode.OutOfControl || !player.Train.ForwardSignalPassedAtDanger
                || !player.Train.ValidateOutOfControlReset())
                return null;

            Train train = player.Train;
            SignalEnvironment environment = Simulator.SignalEnvironment;
            // Reset rebuilds occupation and both routes from the train's position, not from the passed
            // signal. Limit it to a single train and one Stop signal on unbranched track for now.
            if (Simulator.Trains.Count != 1 || train.HoldingSignals.Count != 0 || environment.UsesScriptedSignals || environment.Signals.Count != 1 || environment.Signals[0].Index != request.IncidentAssetIndex || environment.Signals[0].HasJournalUnsupportedScript)
                return null;

            Signal stop = environment.Signals[0];

            if (stop.OverridePermission != SignalPermission.Denied || stop.SignalLR(SignalFunctionType.Normal) != SignalAspectState.Stop
                || stop.EnabledTrain != null || stop.SignalRoute?.Count > 0)
                return null;

            using (MemoryStream bytes = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(bytes))
                {
                    writer.Write((int)train.MUDirection);
                    train.WriteExplorerResetSpeedAuthority(writer);
                    foreach (Direction direction in EnumExtension.GetValues<Direction>())
                    {
                        TrackCircuitPosition position = train.PresentPosition[direction];
                        writer.Write(position.TrackCircuitSectionIndex);
                        writer.Write(position.RouteListIndex);
                        writer.Write(position.Offset);
                        writer.Write((int)position.Direction);
                        EndAuthority authority = train.EndAuthorities[direction];
                        writer.Write((int)authority.EndAuthorityType);
                        writer.Write(authority.LastReservedSection);
                        writer.Write(authority.Distance);
                        TrackCircuitPartialPathRoute route = train.ValidRoutes[direction];
                        writer.Write(route?.Count ?? -1);
                        if (route != null)
                            foreach (TrackCircuitRouteElement element in route)
                            {
                                writer.Write(element.TrackCircuitSection.Index);
                                writer.Write((int)element.Direction);
                                writer.Write((int)element.OutPin[SignalLocation.NearEnd]);
                                writer.Write((int)element.OutPin[SignalLocation.FarEnd]);
                            }
                    }

                    writer.Write(train.OccupiedTrack.Count);
                    foreach (TrackCircuitSection section in train.OccupiedTrack)
                        writer.Write(section.Index);

                    writer.Write((int)stop.HoldState);
                    writer.Write(stop.SignalNumClearAheadActive);
                    writer.Write(stop.NormalNextSignalIndex);
                    JournalSignalRuntimeState signalState = stop.CaptureJournalRuntimeState();
                    writer.Write((int)signalState.BlockState);
                    writer.Write(signalState.ForcePropagation);
                    writer.Write(signalState.Heads.Length);
                    foreach ((SignalAspectState aspect, int drawState) in signalState.Heads)
                    {
                        writer.Write((int)aspect);
                        writer.Write(drawState);
                    }
                    writer.Write(TrackCircuitSection.TrackCircuitList.Count);
                    foreach (TrackCircuitSection section in TrackCircuitSection.TrackCircuitList)
                    {
                        TrackCircuitState state = section.CircuitState;
                        if (section.CircuitType is TrackCircuitType.Junction or TrackCircuitType.Crossover
                            || state.Forced || state.TrainClaimed.Count != 0 || state.TrainPreReserved.Count != 0
                            || (state.TrainReserved != null && !ReferenceEquals(state.TrainReserved.Train, train)))
                            return null;
                        writer.Write(section.Index);
                        writer.Write((int?)state.TrainReserved?.Direction ?? -1);
                        writer.Write(state.SignalReserved);
                        writer.Write(section.SignalsPassingRoutes?.Count ?? 0);
                        if (section.SignalsPassingRoutes != null)
                            foreach (int index in section.SignalsPassingRoutes)
                                writer.Write(index);
                        writer.Write(state.OccupationState.Count);
                        foreach ((Train.TrainRouted occupation, Direction direction) in state.OccupationState)
                        {
                            if (!ReferenceEquals(occupation.Train, train))
                                return null;
                            writer.Write((int)occupation.Direction);
                            writer.Write((int)direction);
                        }
                        foreach (TrackDirection heading in EnumExtension.GetValues<TrackDirection>())
                            foreach (SignalLocation end in EnumExtension.GetValues<SignalLocation>())
                            {
                                writer.Write(section.ActivePins[heading, end].Link);
                                writer.Write((int)section.ActivePins[heading, end].Direction);
                            }
                    }
                    return SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));
                }
            }
        }

        private static void ApplyOutOfControlReset(Train train, OutOfControlResetRequest request)
        {
            train.ResetOutOfControlMode();
            if (!request.LegacyExploreKey)
                train.SignalEvent(TCSEvent.ManualResetOutOfControlMode);
        }
    }
}