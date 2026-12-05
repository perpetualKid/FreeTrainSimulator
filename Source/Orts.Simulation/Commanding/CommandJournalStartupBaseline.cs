using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

namespace Orts.Simulation.Commanding
{
    [MemoryPackable]
    internal sealed partial class CommandJournalStartupBaseline
    {
        private static readonly byte[] signature = "FTSBASE1"u8.ToArray();

        /// <summary>Gets the recording session paired with this initial snapshot.</summary>
        public Guid SessionId { get; }
        /// <summary>Gets the identity of this snapshot within the session.</summary>
        public Guid BaselineId { get; }
        /// <summary>Gets the clock at the initial journal boundary.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the native content route hierarchy.</summary>
        public string RouteHierarchy { get; }
        /// <summary>Gets the path name passed to native restore.</summary>
        public string PathName { get; }
        /// <summary>Gets the location passed to native restore.</summary>
        public WorldLocation InitialLocation { get; }
        /// <summary>Gets detached launch selections for initializing the Explore simulator.</summary>
        public ProfileSelectionsModel ProfileSelections { get; }
        /// <summary>Gets the native simulator snapshot captured before accepting journal inputs.</summary>
        public SimulatorSaveState Snapshot { get; }

        public CommandJournalStartupBaseline(Guid sessionId, Guid baselineId, double clockTime, string routeHierarchy, string pathName,
            WorldLocation initialLocation, ProfileSelectionsModel profileSelections, SimulatorSaveState snapshot)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(routeHierarchy);
            if (sessionId == Guid.Empty || baselineId == Guid.Empty || !double.IsFinite(clockTime))
                throw new ArgumentException("Startup baseline requires session and baseline identities and a finite clock.");
            if (snapshot == null || snapshot.ClockTime != clockTime || snapshot.Activity != null || !string.IsNullOrEmpty(snapshot.TimetableFile))
                throw new ArgumentException("Startup baseline requires a matching Explore snapshot.", nameof(snapshot));

            SessionId = sessionId;
            BaselineId = baselineId;
            ClockTime = clockTime;
            RouteHierarchy = routeHierarchy;
            PathName = pathName;
            InitialLocation = initialLocation;
            ProfileSelections = DetachSelections(profileSelections);
            Snapshot = snapshot;
        }

        internal static ProfileSelectionsModel DetachSelections(ProfileSelectionsModel selections)
        {
            ArgumentNullException.ThrowIfNull(selections);
            return selections.ActivityType != ActivityType.Explorer || string.IsNullOrWhiteSpace(selections.FolderName)
                || string.IsNullOrWhiteSpace(selections.RouteId) || string.IsNullOrWhiteSpace(selections.PathId)
                || string.IsNullOrWhiteSpace(selections.WagonSetId) || !Enum.IsDefined(selections.Season) || !Enum.IsDefined(selections.Weather)
                ? throw new ArgumentException("Startup baseline requires complete Explore launch selections.", nameof(selections))
                : new ProfileSelectionsModel
            {
                ActivityType = ActivityType.Explorer,
                FolderName = selections.FolderName,
                RouteId = selections.RouteId,
                PathId = selections.PathId,
                LocomotiveId = selections.LocomotiveId,
                WagonSetId = selections.WagonSetId,
                StartTime = selections.StartTime,
                Season = selections.Season,
                Weather = selections.Weather,
                GamePlayAction = GamePlayAction.SingleplayerNewGame,
            };
        }

        internal static bool MatchesExploreSelections(Simulator simulator, ProfileSelectionsModel selections) =>
            simulator.ActivityType == ActivityType.Explorer
            && string.Equals(simulator.RouteModel.Parent?.Name, selections.FolderName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(simulator.RouteModel.Id, selections.RouteId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(simulator.PlayerPath?.Id, selections.PathId, StringComparison.OrdinalIgnoreCase);

        internal static string ResolvePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return string.Equals(Path.GetExtension(fullPath), ".baseline", StringComparison.OrdinalIgnoreCase)
                ? fullPath
                : throw new ArgumentException("Use a .baseline destination for a journal startup snapshot.", nameof(path));
        }

        internal Task PublishAsync(string path, CancellationToken cancellationToken) =>
            ReplayJournalSnapshotFile.PublishAsync(path, signature, ReplayJournalSnapshotFile.Freeze(this), false, cancellationToken);

        internal static Task<CommandJournalStartupBaseline> ReadAsync(string path, CancellationToken cancellationToken) =>
            ReplayJournalSnapshotFile.ReadAsync<CommandJournalStartupBaseline>(ResolvePath(path), signature, cancellationToken);
    }
}