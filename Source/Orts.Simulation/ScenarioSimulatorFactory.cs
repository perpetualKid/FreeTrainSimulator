using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.Shim;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

namespace Orts.Simulation
{
    /// <summary>Creates an unstarted simulator from persisted Activity or Explore selections.</summary>
    public static class ScenarioSimulatorFactory
    {
        /// <summary>Resolves the selected content and configures a simulator without starting the simulation.</summary>
        public static async Task<Simulator> CreateAsync(ProfileUserSettingsModel settings, ProfileSelectionsModel selections,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(settings);
            ArgumentNullException.ThrowIfNull(selections);

            FolderModel folder = await selections.SelectedFolder(cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException($"Content folder '{selections.FolderName}' is not registered locally.");
            RouteModel route = await folder.RouteModel(selections.RouteId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException($"Route '{selections.RouteId}' was not found in '{selections.FolderName}'.");

            switch (selections.ActivityType)
            {
                case ActivityType.Explorer:
                case ActivityType.ExploreActivity:
                    PathModel path = await route.PathModel(selections.PathId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException($"Explore path '{selections.PathId}' was not found in route '{selections.RouteId}'.");
                    WagonSetModel wagonSet = await folder.WagonSetModel(selections.WagonSetId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException($"Explore wagon set '{selections.WagonSetId}' was not found in '{selections.FolderName}'.");
                    Simulator explore = await Simulator.CreateAsync(settings, route, cancellationToken).ConfigureAwait(false);
                    if (selections.ActivityType == ActivityType.Explorer)
                        explore.SetExplore(path, wagonSet.SourceFile(), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
                    else
                        explore.SetExploreThroughActivity(path, wagonSet.SourceFile(), selections.StartTime.ToTimeSpan(), selections.Season, selections.Weather);
                    return explore;
                case ActivityType.Activity:
                case ActivityType.None:
                    ActivityModel activity = await route.ActivityModel(selections.ActivityId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidDataException($"Activity '{selections.ActivityId}' was not found in route '{selections.RouteId}'.");
                    Simulator activitySimulator = await Simulator.CreateAsync(settings, route, cancellationToken).ConfigureAwait(false);
                    activitySimulator.SetActivity(activity);
                    return activitySimulator;
                default:
                    throw new ArgumentException($"Activity type '{selections.ActivityType}' is not supported by SimulatorVerifier scenario preparation.", nameof(selections));
            }
        }
    }
}
