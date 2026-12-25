using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Signalling;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;

namespace FreeTrainSimulator.Simulation
{
    /// <summary>Native route definitions and a track world for one simulation session.</summary>
    public sealed class SimulationRoute
    {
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

        /// <summary>Loads native infrastructure without publishing global runtime services.</summary>
        /// <exception cref="InvalidDataException">Required native infrastructure could not be loaded.</exception>
        public static async Task<SimulationRoute> LoadAsync(RouteModel route, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(route);
            cancellationToken.ThrowIfCancellationRequested();

            // Cancel this wait, not reads shared by the native model cache.
            TrackModel track = await route.GetTrackModel(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (track?.TrackDatabase == null)
                throw new InvalidDataException($"Native rail track data is unavailable for route '{route.Id}'.");

            TrackSectionModel sections = await route.GetTrackSectionModel(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (sections?.TrackSections == null)
                throw new InvalidDataException($"Native track sections are unavailable for route '{route.Id}'.");

            foreach (VectorNode node in track.TrackDatabase.VectorNodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (VectorSectionNode section in node.VectorSections)
                {
                    if (!sections.TrackSections.TryGetValue(section.NodeIndex, out TrackSection template) || template == null)
                        throw new InvalidDataException($"Rail node {node.NodeIndex} in route '{route.Id}' references missing native track section {section.NodeIndex}.");
                }
            }

            SignalConfigurationModel signals = await route.GetSignalConfigurationModel(CancellationToken.None).WaitAsync(cancellationToken).ConfigureAwait(false) 
                ?? throw new InvalidDataException($"Native signal configuration is unavailable for route '{route.Id}'.");

            cancellationToken.ThrowIfCancellationRequested();
            TrackWorld world = TrackWorld.Create(track, sections);
            cancellationToken.ThrowIfCancellationRequested();
            return new SimulationRoute(route, sections, signals, world);
        }
    }
}