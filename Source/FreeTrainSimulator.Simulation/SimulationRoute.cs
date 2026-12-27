using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Xna;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Signalling;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Simulation.Commanding.Journaling;
using FreeTrainSimulator.Simulation.Explore;

using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Simulation
{
    /// <summary>Native route definitions and the active track world for the simulator process.</summary>
    public sealed partial class SimulationRoute
    {
        private static readonly Lock startupLock = new Lock();
        private ExploreSession exploreSession;

        public RouteModel Route { get; }
        public TrackSectionModel TrackSections { get; }
        public SignalConfigurationModel SignalConfiguration { get; }
        public TrackWorld TrackWorld { get; }

        private SimulationRoute(RouteModel route, TrackSectionModel trackSections, SignalConfigurationModel signalConfiguration, TrackWorld trackWorld)
        {
            Route = route;
            TrackSections = trackSections;
            SignalConfiguration = signalConfiguration;
            TrackWorld = trackWorld;
        }

        /// <summary>Starts the single Explore session on this process's active route.</summary>
        public ExploreSession StartExplore(ExploreStart start, ExploreDriveRates pilotRates)
        {
            ArgumentNullException.ThrowIfNull(start);
            if (start.PathId != null)
                throw new ArgumentException("Use the asynchronous Explore start to load a native path.", nameof(start));
            return StartExplore(start, pilotRates, null, null, null, default);
        }

        /// <summary>Starts at the beginning of a persisted native path and follows its resolved main traversal.</summary>
        public Task<ExploreSession> StartExploreAsync(string pathId, double tractionAcceleration, double brakeDeceleration, CancellationToken cancellationToken)
            => StartPathExploreAsync(pathId, new ExploreDriveRates { TractionAcceleration = tractionAcceleration, BrakeDeceleration = brakeDeceleration }, null, null, cancellationToken);

        /// <summary>Starts the selected native path with a formation from the route's content folder.</summary>
        public Task<ExploreSession> StartExploreAsync(string pathId, string formationId, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(formationId);
            return StartPathExploreAsync(pathId, null, formationId, null, cancellationToken);
        }

        /// <summary>Restores the recorded start on the same native rail definitions before replaying any operations.</summary>
        public ExploreSession StartExploreReplay(ExploreRecording recording)
        {
            ValidateRecording(recording);
            if (recording.Start.PathId != null)
                throw new ArgumentException("Use asynchronous replay to load the recorded native path.", nameof(recording));
            return StartExplore(recording.Start, recording.PilotRates, null, recording, null, default);
        }

        public Task<ExploreSession> StartExploreReplayAsync(ExploreRecording recording, CancellationToken cancellationToken)
        {
            ValidateRecording(recording);
            cancellationToken.ThrowIfCancellationRequested();
            return recording.Start.PathId == null
                ? Task.FromResult(StartExploreReplay(recording))
                : StartPathExploreAsync(recording.Start.PathId, recording.PilotRates, recording.FormationId, recording, cancellationToken);
        }

        private static void ValidateRecording(ExploreRecording recording)
        {
            ArgumentNullException.ThrowIfNull(recording);
            if (recording.Start == null || string.IsNullOrEmpty(recording.RailRevision) || recording.Operations.IsDefault)
                throw new InvalidDataException("The Explore recording does not contain a complete baseline and history.");
            if (recording.FormationId == null ? recording.FormationRevision != null || recording.PilotRates == null || !recording.PilotRates.Valid
                : string.IsNullOrWhiteSpace(recording.FormationId) || string.IsNullOrWhiteSpace(recording.FormationRevision) || recording.PilotRates != null || recording.Start.PathId == null)
                throw new InvalidDataException("The Explore recording does not identify valid formation data or pilot rates.");
        }

        private async Task<ExploreSession> StartPathExploreAsync(string pathId, ExploreDriveRates pilotRates, string formationId,
            ExploreRecording recording, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(pathId);
            if (pathId is "." or ".." || pathId.EndsWith('.') || pathId.EndsWith(' ') || pathId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Expected a route-owned native path ID, not a file path.", nameof(pathId));

            cancellationToken.ThrowIfCancellationRequested();
            PathModel model = await Route.PathModelUncached(pathId, cancellationToken).ConfigureAwait(false);
            if (model == null)
                throw new InvalidDataException($"Native Explore path '{pathId}' is unavailable.");
            
            PathRouteResolution resolution = PathRouteResolver.Resolve(model, TrackWorld, cancellationToken);
            string error = PathTraversalBuilder.ResolveMainSections(model, resolution, TrackWorld, out ImmutableArray<PathSectionInterval> intervals);
            if (error != null)
                throw new InvalidDataException($"Native Explore path '{pathId}': {error}");
            
            PathNode end = model.PathNodes[resolution.MainRoute.EndNodeIndex];
            if ((end.NodeType & PathNodeType.End) == 0)
                throw new InvalidDataException($"Native Explore path '{pathId}' does not reach an authored end.");
            
            if (resolution.MainRoute.Spans.Any(span => HasUnsupportedPathEvent(model.PathNodes[span.FromNodeIndex])) || HasUnsupportedPathEvent(end))
                throw new InvalidDataException($"Native Explore path '{pathId}' contains an unsupported main-path wait or reversal.");

            PathSectionInterval first = intervals[0];
            ExploreStart start = new ExploreStart
            {
                PathId = pathId,
                NodeIndex = first.NodeIndex,
                SectionIndex = first.SectionIndex,
                SectionOffset = first.StartOffset,
                Direction = ExploreSession.DirectionOf(first),
            };

            if (recording != null && recording.Start != start)
                throw new InvalidDataException("The recorded placement does not match the native Explore path start.");

            ExploreFormation formation = formationId == null ? null : await ExploreFormation.LoadAsync(Route.Parent, formationId, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return StartExplore(start, pilotRates, formation, recording, model, intervals);
        }

        private static bool HasUnsupportedPathEvent(PathNode node) => (node.NodeType & (PathNodeType.Wait | PathNodeType.Reversal)) != 0;

        private ExploreSession StartExplore(ExploreStart start, ExploreDriveRates pilotRates, ExploreFormation formation,
            ExploreRecording recording, PathModel pathModel, ImmutableArray<PathSectionInterval> intervals)
        {
            lock (startupLock)
            {
                if (exploreSession != null || !ReferenceEquals(TrackWorld, TrackWorld.Instance))
                    throw new InvalidOperationException("Explore requires an active route without an existing session.");

                exploreSession = new ExploreSession(this, start, pilotRates, formation, recording, pathModel, intervals);
                return exploreSession;
            }
        }

        /// <summary>Validates native infrastructure and publishes the simulator process's track world.</summary>
        /// <exception cref="InvalidDataException">Required native infrastructure could not be loaded.</exception>
        /// <exception cref="InvalidOperationException">A track world is already active in this process.</exception>
        public static async Task<SimulationRoute> StartAsync(RouteModel route, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(route);
            ILogger logger = ApplicationSession.GetLogger(typeof(SimulationRoute));
            SimulationRoute started;
            try
            {
                started = await StartCoreAsync(route, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException error)
            {
                LogStartupRejected(logger, route.Id, error.Message);
                throw;
            }

            LogWorldPublished(logger, route.Id);
            return started;
        }

        private static async Task<SimulationRoute> StartCoreAsync(RouteModel route, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Cancel this wait, not reads shared by the native model cache.
            TrackModel track = await route.GetTrackModel(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (track?.TrackDatabase == null)
                throw new InvalidDataException($"Native rail track data is unavailable for route '{route.Id}'.");

            TrackSectionModel sections = await route.GetTrackSectionModel(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            List<string> diagnostics = new List<string>();
            if (sections?.TrackSections == null)
                diagnostics.Add($"Native track sections are unavailable for route '{route.Id}'.");
            else
            {
                foreach (VectorNode node in track.TrackDatabase.VectorNodes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    foreach (VectorSectionNode section in node.VectorSections)
                    {
                        if (!sections.TrackSections.TryGetValue(section.NodeIndex, out TrackSection template) || template == null)
                            diagnostics.Add($"Rail node {node.NodeIndex} in route '{route.Id}' references missing native track section {section.NodeIndex}.");
                    }
                }
            }

            ValidateRailConnectors(track.TrackDatabase, route.Id, diagnostics, cancellationToken);

            SignalConfigurationModel signals = await route.GetSignalConfigurationModel(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (signals == null)
                diagnostics.Add($"Native signal configuration is unavailable for route '{route.Id}'.");
            cancellationToken.ThrowIfCancellationRequested();
            if (diagnostics.Count != 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, diagnostics));

            lock (startupLock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (TrackWorld.Instance != null)
                    throw new InvalidOperationException("A track world is already active. Start the native simulation in a fresh process.");

                TrackWorld world = TrackWorld.Create(track, sections);
                cancellationToken.ThrowIfCancellationRequested();
                SimulationRoute simulationRoute = new SimulationRoute(route, sections, signals, world);
                _ = GameService<TrackWorld>.Set(null, world);
                return simulationRoute;
            }
        }

        private static void ValidateRailConnectors(TrackDatabase database, string routeId, List<string> diagnostics, CancellationToken cancellationToken)
        {
            ImmutableArray<TrackNodeBase> nodes = database.TrackNodes;
            ImmutableArray<TrackNodeConnectorIndex> rows = database.TrackNodeConnectors;
            for (int index = 1; index < nodes.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TrackNodeBase node = nodes[index];
                if (node == null)
                    continue;

                TrackNodeConnectorIndex row = !rows.IsDefault && index < rows.Length ? rows[index] : null;
                if (node.NodeIndex != index || row == null || row.NodeIndex != index)
                {
                    AddDiagnostic(index, "missing or mismatched connector row");
                    continue;
                }

                ImmutableArray<TrackNodeConnector> pins = row.TrackNodeConnectors;
                int count = pins.IsDefault ? 0 : pins.Length;
                if (node is VectorNode && count < 2)
                    AddDiagnostic(index, $"missing boundary pin {count} (zero-based)");
                if ((uint)row.InboundCount > (uint)count)
                    AddDiagnostic(index, $"inbound pin count {row.InboundCount} exceeds or is outside the {count} declared pins");
                else if (node is JunctionNode junction && (uint)junction.MainRoute >= (uint)(count - row.InboundCount))
                    AddDiagnostic(index, $"main route {junction.MainRoute} is outside the {count - row.InboundCount} outbound pins");

                for (int pinIndex = 0; pinIndex < count; pinIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TrackNodeConnector pin = pins[pinIndex];
                    if (pin == null)
                        AddDiagnostic(index, $"missing pin {pinIndex} (zero-based)");
                    else if (pin.Link <= 0 || pin.Link >= nodes.Length || nodes[pin.Link] == null)
                        AddDiagnostic(index, $"pin {pinIndex} (zero-based) references missing rail node {pin.Link}");
                }
            }

            void AddDiagnostic(int index, string reason) => diagnostics.Add($"FTS-RAIL-CONNECTOR: Route '{routeId}', rail node {index}: {reason}.");
        }

        [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Published native simulation track world for route {RouteId}.")]
        private static partial void LogWorldPublished(ILogger logger, string routeId);

        [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "Native simulation route {RouteId} rejected: {Diagnostic}")]
        private static partial void LogStartupRejected(ILogger logger, string routeId, string diagnostic);
    }
}