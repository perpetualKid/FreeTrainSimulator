using System;
using System.Collections.Generic;
using System.Collections.Immutable;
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
                BoundaryDigest = digest.ToImmutableArray(),
            } : null, $"{(reset ? nameof(Train.RequestResetSignal) : nameof(Train.RequestSignalPermission))} ({direction})");
        }

        private void ApplyJournalExplorerSignalRequest(ExplorerSignalInput input)
        {
            Train train = Simulator.PlayerLocomotive?.Train;
            if (input.Direction is not (Direction.Forward or Direction.Backward) || input.SignalIndex < 0 || input.RouteIndex < 0
                || input.BoundaryDigest.IsDefault || input.BoundaryDigest.Length != SHA256.HashSizeInBytes || !CanJournalExplorerSignal(train)
                || !train.TryApplyExplorerSignalRequest(input.Direction, input.Reset, (signal, index) =>
                signal.Index == input.SignalIndex && index == input.RouteIndex && CaptureSignalBoundary(train, input.Direction, input.Reset, signal).AsSpan().SequenceEqual(input.BoundaryDigest.AsSpan())))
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
                        // An earlier facing signal can cause CheckExplorerPath to initiate a different clear.
                        if (target.TrackCircuitNextIndex <= 0 || HasOtherFacingSignal(route))
                            return null;
                        // Without the native path origin, CheckExplorerPath rescans instead of trimming.
                        TrackCircuitPosition pathPosition = train.ExplorerSignalRequestPathPosition(direction);
                        int pathIndex = route.GetRouteIndex(pathPosition.TrackCircuitSectionIndex, 0);
                        if (pathIndex < 0 || route[pathIndex].Direction != pathPosition.Direction)
                            return null;
                        int targetIndex = route.GetRouteIndex(target.TrackCircuitIndex, pathIndex);
                        if (targetIndex < pathIndex)
                            return null;
                        TrackCircuitPartialPathRoute extension = target.GetExplorerClearRoute(train);
                        if (extension.Count == 0 || !WriteRoute(extension))
                            return null;
                        if (HasOtherFacingSignal(extension) ? !WriteDownstreamClearBoundary(extension, pathPosition)
                            : target.NormalNextSignalIndex >= 0 || extension[^1].TrackCircuitSection.EndSignals[extension[^1].Direction] != null)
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

                    bool WriteDownstreamClearBoundary(TrackCircuitPartialPathRoute extension, TrackCircuitPosition pathPosition)
                    {
                        TrackCircuitRouteElement last = extension[^1];
                        Signal downstream = last.TrackCircuitSection.EndSignals[last.Direction];
                        if (downstream == null || downstream == target || downstream.TrackCircuitNextIndex <= 0
                            || downstream.NormalNextSignalIndex >= 0)
                            return false;
                        for (int index = 0; index < extension.Count - 1; index++)
                            if (extension[index].TrackCircuitSection.EndSignals[extension[index].Direction] != null)
                                return false;

                        HashSet<int> sections = new HashSet<int>();
                        if (!AddUnbranchedSections(route, sections) || !AddUnbranchedSections(extension, sections))
                            return false;
                        writer.Write(pathPosition.TrackCircuitSectionIndex);
                        writer.Write(pathPosition.Offset);
                        writer.Write((int)pathPosition.Direction);

                        if (!WriteSignal(downstream) || !WriteRoute(downstream.SignalRoute))
                            return false;
                        TrackCircuitPartialPathRoute continuation = downstream.GetExplorerClearRoute(train);
                        if (continuation.Count == 0 || !AddUnbranchedSections(continuation, sections))
                            return false;
                        foreach (TrackCircuitRouteElement element in continuation)
                            if (element.TrackCircuitSection.EndSignals[element.Direction] != null)
                                return false;
                        TrackCircuitRouteElement terminal = continuation[^1];
                        if (terminal.TrackCircuitSection.CircuitType != TrackCircuitType.EndOfTrack)
                        {
                            // Fixed signal routes omit the end-of-track circuit that terminates the scan.
                            int next = terminal.TrackCircuitSection.Pins[terminal.Direction, SignalLocation.NearEnd].Link;
                            if (!downstream.FixedRoute || next <= 0 || TrackCircuitSection.TrackCircuitList[next].CircuitType != TrackCircuitType.EndOfTrack)
                                return false;
                        }
                        return WriteRoute(continuation);
                    }

                    static bool AddUnbranchedSections(TrackCircuitPartialPathRoute path, HashSet<int> sections)
                    {
                        foreach (TrackCircuitRouteElement element in path)
                            if (element.TrackCircuitSection.CircuitType is TrackCircuitType.Junction or TrackCircuitType.Crossover
                                || !sections.Add(element.TrackCircuitSection.Index))
                                return false;
                        return true;
                    }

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
                        if (!reset && train.HoldingSignals.Contains(candidate.Index))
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