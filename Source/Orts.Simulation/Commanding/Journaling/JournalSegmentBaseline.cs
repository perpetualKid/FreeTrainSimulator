using System;
using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.IO;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;

using MemoryPack;

using Orts.Simulation.Commanding.Operations;

namespace Orts.Simulation.Commanding.Journaling
{
    [MemoryPackable]
    internal sealed partial record JournalSegmentBaseline
    {
        /// <summary>Gets the recording session paired with this initial snapshot.</summary>
        public Guid SessionId { get; }
        /// <summary>Gets the identity of this snapshot within the session.</summary>
        public Guid BaselineId { get; }
        /// <summary>Gets the clock at the initial journal boundary.</summary>
        public double ClockTime { get; }
        /// <summary>Gets the native content route hierarchy.</summary>
        public string RouteHierarchy { get; }
        /// <summary>Gets the path name passed to native restore.</summary>
        public required string PathName { get; init; }
        /// <summary>Gets the location passed to native restore.</summary>
        public required WorldLocation InitialLocation { get; init; }
        /// <summary>Gets detached launch selections for initializing the Explore simulator.</summary>
        public ProfileSelectionsModel ProfileSelections { get; }
        /// <summary>Gets the native simulator snapshot captured before accepting journal inputs.</summary>
        public SimulatorSaveState Snapshot { get; }
        /// <summary>Gets the idle built-in independent brake motion, absent in older baselines or when not fitted.</summary>
        public TrainBrakeMotionState EngineBrakeMotion { get; init; }
        /// <summary>The effective external-vigilance setting, absent in clock-only journals.</summary>
        public bool? ExternalVigilance { get; init; }
        /// <summary>Gets the elapsed game clock used by native timers, absent in older journal baselines.</summary>
        public double? GameTime { get; }
        /// <summary>Track occupation directions in snapshot section and occupation-row order; absent in older baselines.</summary>
        public ImmutableArray<ImmutableArray<Direction>> OccupationDirections { get; init; }
        public JournalSignalCheckpoint SignalCheckpoint { get; init; }
        /// <summary>Fuel used but not yet debited from the lead diesel's tank, absent in older baselines.</summary>
        public float? LeadDieselPendingFuelConsumption { get; init; }
        /// <summary>Last reported built-in relay state, absent if the journal does not carry relay timing.</summary>
        public TractionCutOffRelayState? LeadDieselRelayPreviousState { get; init; }
        /// <summary>Remaining game time for an active automatic relay deadline.</summary>
        public double? LeadDieselRelayClosingTimeRemaining { get; init; }
        /// <summary>The lead diesel's exact normalized fuel value, before conversion to snapshot litres.</summary>
        public float? LeadDieselFuelFraction { get; init; }
        public JournalDieselCompanionState DieselCompanion { get; init; }
        public ImmutableArray<byte> AuthoredActivityDigest { get; init; }
        /// <summary>Effective startup weather for plain Explore; absent in earlier journals and other modes.</summary>
        public ExploreWeatherState? ExploreWeather { get; init; }
        /// <summary>Whether this segment captures native slippery-track redraws in the supported driving scope.</summary>
        public bool CapturesSlipperyTrackDraws { get; init; }

        /// <summary>The driving session carried by this verified native snapshot.</summary>
        public DrivingSessionMetadata DrivingSession { get; init; }

        public JournalSegmentBaseline(Guid sessionId, Guid baselineId, double clockTime, string routeHierarchy,
            ProfileSelectionsModel profileSelections, SimulatorSaveState snapshot, double? gameTime)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(routeHierarchy);
            if (sessionId == Guid.Empty || baselineId == Guid.Empty || !double.IsFinite(clockTime))
                throw new ArgumentException("Startup baseline requires session and baseline identities and a finite clock.");
            ProfileSelections = DetachSelections(profileSelections);
            bool activitySnapshot = ProfileSelections.ActivityType is ActivityType.Activity or ActivityType.ExploreActivity;
            if (snapshot == null || snapshot.ClockTime != clockTime || (snapshot.Activity != null) != activitySnapshot
                || !string.IsNullOrEmpty(snapshot.TimetableFile))
                throw new ArgumentException("Startup baseline requires a snapshot matching the launch mode.", nameof(snapshot));
            if (gameTime.HasValue && (!double.IsFinite(gameTime.Value) || gameTime.Value < 0))
                throw new ArgumentOutOfRangeException(nameof(gameTime));

            SessionId = sessionId;
            BaselineId = baselineId;
            ClockTime = clockTime;
            RouteHierarchy = routeHierarchy;
            Snapshot = snapshot;
            GameTime = gameTime;
        }

        internal static ProfileSelectionsModel DetachSelections(ProfileSelectionsModel selections)
        {
            ArgumentNullException.ThrowIfNull(selections);
            if (selections.ActivityType == ActivityType.Activity && !string.IsNullOrWhiteSpace(selections.FolderName)
                && !string.IsNullOrWhiteSpace(selections.RouteId) && !string.IsNullOrWhiteSpace(selections.ActivityId))
                return new ProfileSelectionsModel
                {
                    ActivityType = ActivityType.Activity,
                    FolderName = selections.FolderName,
                    RouteId = selections.RouteId,
                    ActivityId = selections.ActivityId,
                    PathId = selections.PathId,
                    WagonSetId = selections.WagonSetId,
                    StartTime = selections.StartTime,
                    Season = selections.Season,
                    Weather = selections.Weather,
                    GamePlayAction = GamePlayAction.SingleplayerNewGame,
                };
            return !IsExploreMode(selections.ActivityType) || string.IsNullOrWhiteSpace(selections.FolderName)
                || string.IsNullOrWhiteSpace(selections.RouteId) || string.IsNullOrWhiteSpace(selections.PathId)
                || string.IsNullOrWhiteSpace(selections.WagonSetId) || !Enum.IsDefined(selections.Season) || !Enum.IsDefined(selections.Weather)
                ? throw new ArgumentException("Startup baseline requires complete Explore launch selections.", nameof(selections))
                : new ProfileSelectionsModel
            {
                ActivityType = selections.ActivityType,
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

        internal static bool IsExploreMode(ActivityType mode) => mode is ActivityType.Explorer or ActivityType.ExploreActivity;

        internal static bool MatchesExploreSelections(Simulator simulator, ProfileSelectionsModel selections) =>
            simulator.ActivityType == selections.ActivityType && IsExploreMode(simulator.ActivityType)
            && string.Equals(simulator.RouteModel.Parent?.Name, selections.FolderName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(simulator.RouteModel.Id, selections.RouteId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(simulator.PlayerPath?.Id, selections.PathId, StringComparison.OrdinalIgnoreCase);

        internal static bool MatchesActivitySelections(Simulator simulator, ProfileSelectionsModel selections) =>
            simulator.ActivityType == ActivityType.Activity && simulator.ActivityRun != null
            && string.Equals(simulator.RouteModel.Parent?.Name, selections.FolderName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(simulator.RouteModel.Id, selections.RouteId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(simulator.ActivityModel?.Id, selections.ActivityId, StringComparison.OrdinalIgnoreCase);

        internal static bool SameAuthoredActivity(ProfileSelectionsModel left, ProfileSelectionsModel right) =>
            left.ActivityType == ActivityType.Activity && right.ActivityType == ActivityType.Activity
            && string.Equals(left.FolderName, right.FolderName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.RouteId, right.RouteId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.ActivityId, right.ActivityId, StringComparison.OrdinalIgnoreCase);

        internal static bool ValidAuthoredActivitySnapshot(ActivitySaveState snapshot, int eventCount) =>
            snapshot != null && !snapshot.Events.IsDefault && snapshot.Events.Length == eventCount
            && !snapshot.Tasks.IsDefault && snapshot.Tasks.IsEmpty
            && snapshot.TriggeredEvent >= -1 && snapshot.TriggeredEvent < eventCount
            && (!snapshot.DeferredCompletionEvent.HasValue
                || (snapshot.DeferredCompletionEvent.Value >= 0 && snapshot.DeferredCompletionEvent.Value < eventCount));

        internal static string ResolvePath(string path)
        {
            string fullPath = Path.GetFullPath(path);
            return string.Equals(Path.GetExtension(fullPath), ".baseline", StringComparison.OrdinalIgnoreCase)
                ? fullPath
                : throw new ArgumentException("Use a .baseline destination for a journal startup snapshot.", nameof(path));
        }

        internal Task PublishAsync(string path, ReadOnlyMemory<byte> header, CancellationToken cancellationToken) =>
            JournalSnapshotFile.PublishAsync(path, header, JournalSnapshotFile.Freeze(this), false, cancellationToken);

        internal static async Task<JournalSegmentBaseline> ReadAsync(string path, CancellationToken cancellationToken)
        {
            return await FileStreamOperations.ReadAsync(ResolvePath(path), FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous, static async (stream, token) =>
            {
                await RecoveryBaselineHeaderCodec.SkipAsync(stream, token).ConfigureAwait(false);
                JournalSegmentBaseline baseline = await JournalSnapshotFile.ReadPayloadAsync<JournalSegmentBaseline>(stream, token).ConfigureAwait(false);
                baseline?.ValidateCheckpointState();
                return baseline;
            }, cancellationToken).ConfigureAwait(false);
        }

        internal void ValidateCheckpointState()
        {
            if (CapturesSlipperyTrackDraws && (ProfileSelections.ActivityType != ActivityType.Explorer || !GameTime.HasValue))
                throw new InvalidDataException("Invalid slippery-track journal capability.");
            if (ExploreWeather.HasValue && (ProfileSelections.ActivityType != ActivityType.Explorer || !string.IsNullOrEmpty(Snapshot.WeatherFile) || !ExploreWeather.Value.Valid()
                || ExploreWeather.Value.Type != Snapshot.Weather))
                throw new InvalidDataException("Invalid Explore weather baseline.");
            if (ProfileSelections.ActivityType == ActivityType.Activity && (AuthoredActivityDigest.IsDefault || AuthoredActivityDigest.Length != SHA256.HashSizeInBytes))
                throw new InvalidDataException("Missing authored Activity definition digest.");
            ValidateOccupationDirections();
            ValidateSignalTopology();
        }

        private void ValidateSignalTopology()
        {
            if (SignalCheckpoint == null)
                return;

            ImmutableArray<SignalSaveState> signals = Snapshot.SignalEnvironmentSaveState?.Signals ?? default;
            ImmutableArray<Direction?> directions = SignalCheckpoint.OwnerDirections;
            if (SignalCheckpoint.TopologyDigest.IsDefault || SignalCheckpoint.TopologyDigest.Length != SHA256.HashSizeInBytes
                || directions.IsDefaultOrEmpty || directions.Length != (signals.IsDefault ? 0 : signals.Length) || SignalCheckpoint.RuntimeStates.IsDefault
                || SignalCheckpoint.RuntimeStates.Length != directions.Length || SignalCheckpoint.UpdateCursor < 0 || SignalCheckpoint.UpdateCursor >= directions.Length)
                throw new InvalidDataException("Journal signal topology or ownership metadata is invalid.");

            for (int i = 0; i < directions.Length; i++)
            {
                Direction? direction = directions[i];
                if (signals[i] == null || direction.HasValue != (signals[i].EnabledTrainNumber >= 0) || (direction.HasValue && direction.Value is not (Direction.Forward or Direction.Backward)))
                    throw new InvalidDataException("Journal signal owner direction does not match the saved signal.");
            }
        }

        private void ValidateOccupationDirections()
        {
            if (OccupationDirections.IsDefault)
                return;

            ImmutableArray<TrackCircuitSectionSaveState> sections = Snapshot.SignalEnvironmentSaveState?.TrackCircuitSections ?? default;
            if (sections.IsDefault || sections.Length != OccupationDirections.Length)
                throw new InvalidDataException("Journal occupation directions do not match the saved track circuits.");

            for (int i = 0; i < sections.Length; i++)
            {
                ImmutableArray<Direction> directions = OccupationDirections[i];
                ImmutableArray<TrainReservationItemSaveState> rows = sections[i]?.TrackCircuitState?.OccupationStates ?? default;
                if (rows.IsDefault || directions.IsDefault || directions.Length != rows.Length)
                    throw new InvalidDataException("Journal occupation directions do not match the saved circuit occupation rows.");
                foreach (Direction direction in directions)
                {
                    if (direction is not (Direction.Forward or Direction.Backward))
                        throw new InvalidDataException("Journal circuit occupation direction is invalid.");
                }
            }
        }
    }
}