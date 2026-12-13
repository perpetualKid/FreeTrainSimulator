using System;
using System.IO;
using System.Security.Cryptography;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Signalling;

using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Signalling;
using Orts.Simulation.Track;

namespace Orts.Simulation.Commanding
{
    public partial class CommandLog
    {
        internal void RecordExplorerSignalRequest(Train train, Direction direction, bool reset, Signal signal, int routeIndex)
        {
            if (executingReplay)
                return;

            MSTSLocomotive locomotive = Simulator.PlayerLocomotive;
            bool active = PeriodicCommandJournalAcceptingInputs && commandJournalSelections != null;
            byte[] digest = active && CanJournalExplorerSignal(train) ? CaptureSignalBoundary(train, direction, reset, signal) : null;
            bool valid = double.IsFinite(Simulator.ClockTime);
            CapturePeriodicCabInput(locomotive, digest != null, valid, digest != null && valid ? new ExplorerSignalInput(Simulator.ClockTime)
            {
                Direction = direction,
                Reset = reset,
                SignalIndex = signal.Index,
                RouteIndex = routeIndex,
                BoundaryDigest = digest,
            } : null, $"{(reset ? nameof(Train.RequestResetSignal) : nameof(Train.RequestSignalPermission))} ({direction})");
        }

        private void ApplyJournalExplorerSignalRequest(ExplorerSignalInput input)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            if (input.Direction is not (Direction.Forward or Direction.Backward) || input.SignalIndex < 0 || input.RouteIndex < 0 || input.BoundaryDigest?.Length != SHA256.HashSizeInBytes || !CanJournalExplorerSignal(train)
                || !train.TryApplyExplorerSignalRequest(input.Direction, input.Reset, (signal, index) =>
                signal.Index == input.SignalIndex && index == input.RouteIndex && CaptureSignalBoundary(train, input.Direction, input.Reset, signal).AsSpan().SequenceEqual(input.BoundaryDigest)))
                throw new InvalidDataException("Explore signal replay does not match the recorded target, route, or authority.");
        }

        private bool CanJournalExplorerSignal(Train train) => IsOriginalExploreLocomotive(Simulator.PlayerLocomotive) && ReferenceEquals(Simulator.OriginalPlayerTrain, train) && train.ControlMode == TrainControlMode.Explorer
            && !MultiPlayerManager.IsMultiPlayer() && !Simulator.SignalEnvironment.UsesScriptedSignals;

        private byte[] CaptureSignalBoundary(Train train, Direction direction, bool reset, Signal target)
        {
            using (MemoryStream bytes = new MemoryStream())
            {
                using (BinaryWriter writer = new BinaryWriter(bytes))
                {
                    writer.Write(train.Number);
                    TrackCircuitPosition position = train.PresentPosition[direction];
                    writer.Write(position.TrackCircuitSectionIndex);
                    writer.Write(position.RouteListIndex);
                    writer.Write(position.Offset);
                    writer.Write((int)position.Direction);

                    TrackCircuitPartialPathRoute route = train.ValidRoutes[direction];
                    if (!WriteRoute(route))
                        return null;

                    Train.TrainRouted owner = target.EnabledTrain;
                    if ((reset && owner == null) || !WriteSignal(target) || !WriteRoute(target.SignalRoute))
                        return null;
                    if (!reset)
                    {
                        // CheckExplorerPath can request a fresh extension. Only admit a clear with no
                        // other facing signal in its current or prospective route (no propagation).
                        if (target.TrackCircuitNextIndex <= 0 || HasOtherFacingSignal(route))
                            return null;
                        TrackCircuitPartialPathRoute extension = target.GetExplorerClearRoute(train);
                        if (extension.Count == 0 || HasOtherFacingSignal(extension) || !WriteRoute(extension))
                            return null;
                    }
                    else
                    {
                        // Reset follows the same routed owner even beyond the train route.
                        Signal signal = target;
                        int remaining = Simulator.SignalEnvironment.Signals.Count;
                        while (signal != null && signal.EnabledTrain == owner)
                        {
                            if (remaining-- == 0 || !WriteSignal(signal) || !WriteRoute(signal.SignalRoute))
                                return null;
                            int next = signal.NormalNextSignalIndex;
                            writer.Write(next);
                            signal = next >= 0 && next < Simulator.SignalEnvironment.Signals.Count ? Simulator.SignalEnvironment.Signals[next] : null;
                        }
                        writer.Write(signal?.EnabledTrain?.Train.Number ?? -1);
                        writer.Write((int?)signal?.EnabledTrain?.Direction ?? -1);
                    }
                    return SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length)));

                    bool HasOtherFacingSignal(TrackCircuitPartialPathRoute path)
                    {
                        foreach (TrackCircuitRouteElement element in path)
                        {
                            Signal end = element.TrackCircuitSection.EndSignals[element.Direction];
                            if (end != null && end != target)
                                return true;
                        }
                        return false;
                    }

                    bool WriteSignal(Signal candidate)
                    {
                        writer.Write(candidate?.Index ?? -1);
                        if (candidate == null)
                            return true;
                        if (candidate.HasJournalUnsupportedScript || (candidate.EnabledTrain != null && !ReferenceEquals(candidate.EnabledTrain.Train, train)))
                            return false;
                        writer.Write(candidate.EnabledTrain?.Train.Number ?? -1);
                        writer.Write((int?)candidate.EnabledTrain?.Direction ?? -1);
                        writer.Write((int)candidate.SignalLR(SignalFunctionType.Normal));
                        writer.Write((int)candidate.OverridePermission);
                        writer.Write((int)candidate.HoldState);
                        writer.Write(candidate.SignalNumClearAheadActive);
                        writer.Write(candidate.NormalNextSignalIndex);
                        return true;
                    }

                    bool WriteRoute(TrackCircuitPartialPathRoute route)
                    {
                        writer.Write(route?.Count ?? -1);
                        if (route == null)
                            return true;
                        foreach (TrackCircuitRouteElement element in route)
                        {
                            TrackCircuitSection section = element.TrackCircuitSection;
                            TrackCircuitState state = section.CircuitState;
                            if (state.Forced || state.TrainClaimed.Count != 0 || state.TrainPreReserved.Count != 0
                                || (state.TrainReserved != null && !ReferenceEquals(state.TrainReserved.Train, train)))
                                return false;
                            writer.Write(section.Index);
                            writer.Write((int)element.Direction);
                            writer.Write(section.JunctionLastRoute);
                            writer.Write(section.JunctionSetManual);
                            writer.Write(section.SignalsPassingRoutes?.Count ?? 0);
                            if (section.SignalsPassingRoutes != null)
                                foreach (int signalIndex in section.SignalsPassingRoutes)
                                    if (!WriteSignal(Simulator.SignalEnvironment.Signals[signalIndex]))
                                        return false;
                            writer.Write((int)element.OutPin[SignalLocation.NearEnd]);
                            writer.Write((int)element.OutPin[SignalLocation.FarEnd]);
                            writer.Write(state.TrainReserved?.Train.Number ?? -1);
                            writer.Write((int?)state.TrainReserved?.Direction ?? -1);
                            writer.Write(state.SignalReserved);
                            writer.Write(state.OccupationState.Count);
                            foreach ((Train.TrainRouted occupation, Direction occupationDirection) in state.OccupationState)
                            {
                                if (!ReferenceEquals(occupation.Train, train))
                                    return false;
                                writer.Write((int)occupation.Direction);
                                writer.Write((int)occupationDirection);
                            }
                            foreach (TrackDirection heading in EnumExtension.GetValues<TrackDirection>())
                            {
                                if (!WriteSignal(section.EndSignals[heading]))
                                    return false;
                                foreach (TrackCircuitSignalList signals in section.CircuitItems.TrackCircuitSignals[heading])
                                {
                                    writer.Write(signals.Count);
                                    foreach (TrackCircuitSignalItem item in signals)
                                        if (!WriteSignal(item.Signal))
                                            return false;
                                }
                                TrackCircuitSignalList speedPosts = section.CircuitItems.TrackCircuitSpeedPosts[heading];
                                writer.Write(speedPosts.Count);
                                foreach (TrackCircuitSignalItem item in speedPosts)
                                    if (!WriteSignal(item.Signal))
                                        return false;
                                foreach (SignalLocation end in EnumExtension.GetValues<SignalLocation>())
                                {
                                    writer.Write(section.ActivePins[heading, end].Link);
                                    writer.Write((int)section.ActivePins[heading, end].Direction);
                                }
                            }
                        }
                        return true;
                    }
                }
            }
        }
    }
}