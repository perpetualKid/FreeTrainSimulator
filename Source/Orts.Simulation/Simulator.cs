// COPYRIGHT 2009, 2010, 2011, 2012, 2013 by the Open Rails project.
// 
// This file is part of Open Rails.
// 
// Open Rails is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
// 
// Open Rails is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
// 
// You should have received a copy of the GNU General Public License
// along with Open Rails.  If not, see <http://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Snapshots;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.Shim;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using GetText;

using Microsoft.Xna.Framework;

using Orts.Formats.Msts;
using Orts.Formats.Msts.Files;
using Orts.Formats.Msts.Models;
using Orts.Formats.OpenRails.Files;
using Orts.Formats.OpenRails.Models;
using Orts.Scripting.Api;
using Orts.Simulation.AIs;
using Orts.Simulation.Activities;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Commanding;
using Orts.Simulation.Multiplayer.Messaging;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks.SubSystems;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.Signalling;
using Orts.Simulation.Timetables;
using Orts.Simulation.Track;
using Orts.Simulation.World;

using Activity = Orts.Simulation.Activities.Activity;

namespace Orts.Simulation
{
    public class PlayerTrainChangedEventArgs : EventArgs
    {
        public Train PreviousTrain { get; }
        public Train CurrentTrain { get; }

        public PlayerTrainChangedEventArgs(Train previousTrain, Train currentTrain)
        {
            PreviousTrain = previousTrain;
            CurrentTrain = currentTrain;
        }
    }

    public class QueryCarViewerLoadedEventArgs : EventArgs
    {
        public TrainCar Car { get; }

        public bool Loaded { get; set; }

        public QueryCarViewerLoadedEventArgs(TrainCar car)
        {
            Car = car;
        }
    }

    /// <summary>
    /// This contains all the essential code to operate trains along paths as defined
    /// in the activity.   It is meant to operate in a separate thread it handles the
    /// following:
    ///    track paths
    ///    switch track positions
    ///    signal indications
    ///    calculating positions and velocities of trains
    ///    
    /// Update is called regularly to
    ///     do physics calculations for train movement
    ///     compute new signal indications
    ///     operate ai trains
    ///     
    /// All keyboard input comes from the viewer class as calls on simulator's methods.
    /// </summary>
    public sealed class Simulator : IGameTimeSource,
        ISaveStateApi<SimulatorSaveState>,
        ISaveStateRestoreApi<TrainSaveState, Train>,
        ISaveStateRestoreApi<TrainSaveState, AITrain>
    {

        private string exploreConsist;
        private string timeTableFile;
        private bool playerSwitchOngoing;

        public static ICatalog Catalog { get; private set; }

        public static Simulator Instance { get; private set; }

        public const float MaxStoppedMpS = 0.1f; // stopped is taken to be a speed less than this 

        public bool GamePaused { get; set; }
        public float GameSpeed { get; set; } = 1;
        /// <summary>
        /// Monotonically increasing time value (in seconds) for the simulation. Starts at 0 and only ever increases, at <see cref="GameSpeed"/>.
        /// Does not change if game is <see cref="GamePaused"/>.
        /// </summary>
        public double GameTime { get; private set; }
        /// <summary>
        /// "ClockTime of day" clock value (in seconds) for the simulation. Starts at activity start time and may increase, at <see cref="GameSpeed"/>,
        /// or jump forwards or jump backwards.
        /// </summary>
        public double ClockTime { get; set; }
        // while Simulator.Update() is running, objects are adjusted to this target time 
        // after Simulator.Update() is complete, the simulator state matches this time

        public ProfileUserSettingsModel UserSettings { get; }
        /// <summary>The driving session carried across saves and journal runs.</summary>
        public DrivingSessionMetadata DrivingSession { get; private set; }

        /// <summary>Adopts an identity from a verified source or initializes an untagged driving session.</summary>
        public void InitializeDrivingSession(ProfileSelectionsModel selections, DrivingSessionMetadata inherited)
        {
            if (inherited != null && inherited.SessionId != Guid.Empty)
            {
                DrivingSession = inherited;
                return;
            }

            DrivingSession ??= new DrivingSessionMetadata
            {
                SessionId = Guid.NewGuid(),
                FolderName = selections.FolderName,
                RouteId = selections.RouteId,
                Mode = selections.ActivityType,
                ScenarioId = selections.ActivityType switch
                {
                    ActivityType.Activity => selections.ActivityId,
                    ActivityType.TimeTable => selections.TimetableSet,
                    ActivityType.Explorer or ActivityType.ExploreActivity => selections.PathId,
                    _ => null,
                },
            };
        }

        private bool? advancedAdhesionOverride;
        public bool AdvancedAdhesionEnabled
        {
            get => advancedAdhesionOverride ?? UserSettings.AdvancedAdhesion;
            internal set => advancedAdhesionOverride = value;
        }

        public bool MetricUnits { get; }
        public FolderStructure.ContentFolder.RouteFolder RouteFolder { get; }
        public RouteModel RouteModel { get; private set; }
        public ActivityModel ActivityModel { get; private set; }
        public TimetableModel TimetableModel { get; private set; }
        public ActivityType ActivityType { get; private set; }
        public PathModel PlayerPath { get; private set; }

        // Primary Simulator Data 
        // These items represent the current state of the simulator 
        // In multiplayer games, these items must be kept in sync across all players
        // These items are what are saved and loaded in a game save.
        public string TimetableFileName { get; set; }
        public bool TimetableMode { get; private set; }
        public bool PreUpdate { get; internal set; }
        public ActivityFile ActivityFile { get; private set; }
        internal ImmutableArray<byte> AuthoredActivityDigest { get; private set; }
        public Activity ActivityRun { get; private set; }
        public TrainList Trains { get; private set; }
        public Dictionary<int, Train> TrainDictionary { get; } = new Dictionary<int, Train>();
        public Dictionary<string, Train> NameDictionary { get; } = new Dictionary<string, Train>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<int, AITrain> AutoGenDictionary { get; } = new Dictionary<int, AITrain>();
#pragma warning disable CA1002 // Do not expose generic lists
        public List<int> StartReference { get; } = new List<int>();
#pragma warning restore CA1002 // Do not expose generic lists
        public Weather Weather { get; } = new Weather();
        internal WagonWheelGeometry WheelGeometry { get; } = new WagonWheelGeometry();
        internal TileManager PhysicsTiles { get; }

        // reset updated variable once it is fetched
        private EnvironmentalCondition weatherConditionUpdate;
        public EnvironmentalCondition UpdatedWeatherCondition
        {
            get
            {
                EnvironmentalCondition returnCondition = weatherConditionUpdate;
                weatherConditionUpdate = null;
                return returnCondition;
            }
            set
            {
                weatherConditionUpdate = value;
            }
        }

        public float CurveDurability { get; private set; }  // Sets the durability due to curve speeds in TrainCars - read from consist file.

        public SignalEnvironment SignalEnvironment { get; private set; }
        public AI AI { get; private set; }
        public SeasonType Season { get; private set; }
        public WeatherType WeatherType { get; set; }
        public string UserWeatherFile { get; private set; } = string.Empty;

        public string ConsistFileName { get; private set; }
        internal string ExploreConsistName { get; private set; }

        public LevelCrossings LevelCrossings { get; private set; }

        private SuperElevation superElevation;
        public SuperElevation SuperElevation
        {
            get
            {
                superElevation ??= new SuperElevation(this);
                return superElevation;
            }
            private set => superElevation = value;
        }

        // Used in save and restore form
        public string PathName { get; set; } = "<unknown>";
        public WorldLocation InitialLocation { get; private set; }
        public HazardManager HazardManager { get; }
        public FuelManager FuelManager { get; private set; }

        public ContainerManager ContainerManager { get; }

#pragma warning disable CA1002 // Do not expose generic lists
        public List<MovingTable> MovingTables { get; } = new List<MovingTable>();
        public List<CarSpawners> CarSpawnerLists { get; } = new List<CarSpawners>();
#pragma warning restore CA1002 // Do not expose generic lists
        public ClockList Clocks { get; private set; }           // List of OR-Clocks given by externe file "openrails\clocks.dat"

        // timetable pools
        public Poolholder PoolHolder { get; private set; }

        // player locomotive
        private MSTSLocomotive playerLocomotive;
        public MSTSLocomotive PlayerLocomotive
        {
            get => playerLocomotive;
            set
            {
                if (ReferenceEquals(playerLocomotive, value))
                    return;
                MSTSLocomotive previous = playerLocomotive;
                playerLocomotive = value;
                if (previous?.TrainControlSystem != null)
                    Log?.OnPlayerTcsDeparted(previous.TrainControlSystem);
            }
        }

        // <CJComment> Works but not entirely happy about this arrangement. 
        // Confirmer should be part of the Viewer, rather than the Simulator, as it is part of the user interface.
        // Perhaps an Observer design pattern would be better, so the Simulator sends messages to any observers. </CJComment>
        public Confirmer Confirmer { get; private set; }
        public TrainEvent SoundNotify { get; set; } = TrainEvent.None;
        public ScriptManager ScriptManager { get; private set; }

        public bool IsAutopilotMode { get; private set; }

        public bool UpdaterWorking { get; set; }
        public Train OriginalPlayerTrain { get; private set; } // Used in Activity mode

        public bool PlayerIsInCab { get; set; }
        public event EventHandler<CameraPresentationRequestedEventArgs> CameraPresentationRequested;

        internal void ApplyCameraPresentation(CameraReplayRequest request, double clockTime)
            => CameraPresentationRequested?.Invoke(this, new CameraPresentationRequestedEventArgs(request, clockTime));

        public MovingTable ActiveMovingTable { get; set; }

        public bool HasUncapturableTimetableTurntable => TimetableMode && MovingTables.OfType<TurnTable>().Any(table => table.HasUncapturableCarPositions);

        // Replay functionality!
        public CommandLog Log { get; set; }

        /// <summary>Use shorter rollover thresholds when opening step-recording journals on Windows.</summary>
        public bool ShortJournalRollover { get; set; }
        /// <summary>Experimental simulation-time interval for recording interim checkpoints; zero disables capture.</summary>
        public double InterimCheckpointIntervalSeconds { get; set; }
        public ReplayEntryBuffer PendingReplayEntries { get; } = new ReplayEntryBuffer();
        private readonly Action<double> nativeUpdate;

        /// <summary>
        /// True if a replay is in progress.
        /// Used to show some confirmations which are only valuable during replay (e.g. uncouple or resume activity).
        /// Also used to show the replay countdown in the HUD.
        /// </summary>
        public bool IsReplaying => Log?.ReplayActive == true;

        public TrainSwitcherData TrainSwitcher { get; } = new TrainSwitcherData();

        public event EventHandler WeatherChanged;
        public event EventHandler AllowedSpeedRaised;
        public event EventHandler PlayerLocomotiveChanged;
        public event EventHandler<PlayerTrainChangedEventArgs> PlayerTrainChanged;
        public event EventHandler<QueryCarViewerLoadedEventArgs> QueryCarViewerLoaded;
        public event EventHandler RequestTTDetachWindow;

        public float TimetableLoadedFraction { get; internal set; }    // Set by AI.PrerunAI(), Get by GameStateRunActivity.Update()

        public static async Task<Simulator> CreateAsync(ProfileUserSettingsModel userSettings, RouteModel routeModel, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(userSettings);
            ArgumentNullException.ThrowIfNull(routeModel);

            Simulator simulator = new Simulator(userSettings, routeModel);
            RuntimeResolver runtimeResolver = new RuntimeResolver();
            RuntimeDataResolver routeData = await RuntimeDataResolver.PrepareAsync(routeModel, simulator.MetricUnits, runtimeResolver, cancellationToken).ConfigureAwait(false);
            simulator.FuelManager = new FuelManager(routeData.TrackWorld.TrackDatabase);
            cancellationToken.ThrowIfCancellationRequested();
            routeData.Publish();
            return simulator;
        }

        private Simulator(ProfileUserSettingsModel userSettings, RouteModel routeModel)
        {
            nativeUpdate = UpdateNative;
            Instance = this;
            CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.AssemblyName, null, RuntimeInfo.LocalesFolder);
            Catalog = CatalogManager.Catalog;

            TimetableMode = false;

            UserSettings = userSettings ?? throw new ArgumentNullException(nameof(userSettings));
            GamePaused = userSettings.PauseAtStart;

            RouteModel = routeModel ?? throw new ArgumentNullException(nameof(routeModel));
            RouteFolder = routeModel.MstsRouteFolder();
            if (Directory.Exists(RouteFolder.TilesFolder))
                PhysicsTiles = new TileManager(RouteFolder.TilesFolder, false);

            // TODO 2025-01-29 refactor to use route specific configuration settings
            if (RouteModel.Settings.TryGetValue("OpenComputerTrainDoors", out string trainDoorsSetting) && bool.TryParse(trainDoorsSetting, out bool openComputerTrainDoors))
                UserSettings.ComputerTrainDoors = openComputerTrainDoors;

            MetricUnits = userSettings.MeasurementUnit == MeasurementUnit.Route ? RouteModel.MetricUnits : (userSettings.MeasurementUnit == MeasurementUnit.Metric || userSettings.MeasurementUnit == MeasurementUnit.System && System.Globalization.RegionInfo.CurrentRegion.IsMetric);

            string carSpawnFile = RouteFolder.CarSpawnerFile;
            if (File.Exists(carSpawnFile))
            {
                CarSpawnerFile csf = new CarSpawnerFile(carSpawnFile, RouteFolder.ShapesFolder);
                CarSpawnerLists.Add(csf.CarSpawners);
            }

            if (File.Exists(carSpawnFile = RouteFolder.OpenRailsCarSpawnerFile))
            {
                ORCarSpawnerFile acsf = new ORCarSpawnerFile(carSpawnFile, RouteFolder.ShapesFolder);
                CarSpawnerLists.AddRange(acsf.CarSpawners);
            }

            //Load OR-Clock if external file "openrails\clock.dat" exists --------------------------------------------------------
            string clockFile = Path.Combine(RouteFolder.OpenRailsRouteFolder, "clocks.dat");
            if (File.Exists(clockFile))
            {
                ClockFile cf = new ClockFile(clockFile, RouteFolder.ShapesFolder);
                Clocks = cf.Clocks;
            }

            Confirmer = new Confirmer(this);
            HazardManager = new HazardManager();
            ScriptManager = new ScriptManager();
            ContainerManager = new ContainerManager(this);
            Log = new CommandLog(this);
        }

        public void SetActivity(ActivityModel activityModel)
        {
            ArgumentNullException.ThrowIfNull(activityModel, nameof(activityModel));
            ActivityModel = activityModel;
            ActivityType = activityModel.ActivityType;

            string activityPath = activityModel.SourceFile();
            using (FileStream definition = File.Open(activityPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                ActivityFile = new ActivityFile(activityPath);
                AuthoredActivityDigest = ActivityFile.ReadsExternalIncludes ? default : ImmutableArray.CreateRange(SHA256.HashData(definition));
            }

            // check for existence of activity file in OpenRails subfolder
            activityPath = Path.Combine(RouteFolder.OpenRailsActivitiesFolder, Path.GetFileName(activityPath));
            if (File.Exists(activityPath))
            {
                AuthoredActivityDigest = default;
                ORActivitySettingsFile orActivitySettings = new ORActivitySettingsFile(activityPath);
                OverrideUserSettings(UserSettings, orActivitySettings.Activity);    // Override user settings for the purposes of this activity
                //TODO override Activity.Activity.AIHornAtCrossings from orActivitySettings
            }

            ActivityRun = new Activity(ActivityFile, activityModel, this);

            ClockTime = activityModel.StartTime.ToTimeSpan().TotalSeconds;
            Season = activityModel.Season;
            WeatherType = activityModel.Weather;
            if (ActivityFile.Activity.ActivityRestrictedSpeedZones != null)
            {
                ActivityRun.AddRestrictZones(ActivityFile.Activity.ActivityRestrictedSpeedZones);
            }
            IsAutopilotMode = true;
        }

        public void SetExplore(PathModel pathModel, string consist, TimeSpan startTime, SeasonType season, WeatherType weather)
        {
            ArgumentNullException.ThrowIfNull(pathModel, nameof(pathModel));

            PlayerPath = pathModel;
            exploreConsist = Path.GetFileNameWithoutExtension(consist);
            ClockTime = startTime.TotalSeconds;
            Season = season;
            WeatherType = weather;
            ActivityType = ActivityType.Explorer;

        }

        public void SetExploreThroughActivity(PathModel pathModel, string consist, TimeSpan startTime, SeasonType season, WeatherType weather)
        {
            ArgumentNullException.ThrowIfNull(pathModel, nameof(pathModel));

            PlayerPath = pathModel;
            DateTime timestamp = DateTime.Now;
            ActivityModel = new ActivityModel()
            {
                Name = $"ea${RouteFolder.RouteName}${timestamp:yyyyMMddHHmmss}",
                Id = $"ea${RouteFolder.RouteName}${timestamp:yyyyMMddHHmmss}",
                StartTime = TimeOnly.FromTimeSpan(startTime),
                Season = season,
                Weather = weather,
            };
            ActivityType = ActivityType.ExploreActivity;
            ActivityFile = new ActivityFile((int)startTime.TotalSeconds, Path.GetFileNameWithoutExtension(consist));
            ActivityRun = new Activity(ActivityFile, ActivityModel, this);
            exploreConsist = Path.GetFileNameWithoutExtension(consist);
            ClockTime = startTime.TotalSeconds;
            Season = season;
            WeatherType = weather;
            IsAutopilotMode = true;
        }

        public void SetTimetableOptions(TimetableModel timetableModel, string trainPath, SeasonType season, WeatherType weather, string weatherFile)
        {
            TimetableModel = timetableModel;
            timeTableFile = timetableModel.SourceFile();
            PathName = trainPath;

            Season = season;
            WeatherType = weather;
            // check for user defined weather file
            UserWeatherFile = weatherFile;
            ActivityType = ActivityType.TimeTable;
        }

        public void Start(CancellationToken cancellationToken)
        {
            if (ActivityModel != null && ActivityModel.Settings.TryGetValue("LoadStationStock", out string loadStationStockfile) && !string.IsNullOrEmpty(loadStationStockfile))
            {
                ContainerManager.LoadPopulationFromFile(Path.Combine(RouteFolder.OpenRailsActivitiesFolder, Path.ChangeExtension(loadStationStockfile, ".load-stations-loads-or")));
            }
            SignalEnvironment = new SignalEnvironment(UserSettings.UseLocationPassingPaths, cancellationToken);
            if (ActivityRun?.TempSpeedPostItems?.Count > 0)
                SignalEnvironment.AddRuntimeSpeedPosts(ActivityRun.TempSpeedPostItems);
            MovingTables.AddRange(MovingTableFile.ReadTurntableFile(Path.Combine(RouteFolder.OpenRailsRouteFolder, "turntables.dat")));
            LevelCrossings = new LevelCrossings();
            Trains = new TrainList(this);
            PoolHolder = new Poolholder();

            _ = IsAutopilotMode ? InitializeAPTrains(cancellationToken) : InitializeTrains(cancellationToken);

            // start activity logging if required
            if (UserSettings.EvaluationStationStops && ActivityRun != null)
            {
                string stationLogFile = DeriveLogFile("Stops");
                if (!string.IsNullOrEmpty(stationLogFile))
                {
                    ActivityRun.StartStationLogging(stationLogFile);
                }
            }
        }

        public void StartTimetable(CancellationToken cancellationToken)
        {
            TimetableMode = true;
            SignalEnvironment = new SignalEnvironment(true, cancellationToken);
            (MovingTables as List<MovingTable>).AddRange(MovingTableFile.ReadTurntableFile(Path.Combine(RouteFolder.OpenRailsRouteFolder, "turntables.dat")));
            LevelCrossings = new LevelCrossings();
            Trains = new TrainList(this);
            PoolHolder = new Poolholder(timeTableFile, cancellationToken);

            TimetableInfo TTinfo = new TimetableInfo();
            List<TTTrain> allTrains = TTinfo.ProcessTimetable(timeTableFile, PathName, cancellationToken);
            TTTrain playerTTTrain = allTrains[0];

            AI = new AI(this, allTrains, playerTTTrain.FormedOf, playerTTTrain.FormedOfType, playerTTTrain, cancellationToken);
            ClockTime = AI.ClockTime;

            if (playerTTTrain != null)
            {
                playerTTTrain.CalculatePositionOfCars(); // calculate position of player train cars
                playerTTTrain.PostInit();               // place player train after pre-running of AI trains
                if (!TrainDictionary.ContainsKey(playerTTTrain.Number))
                    TrainDictionary.Add(playerTTTrain.Number, playerTTTrain);
                if (!NameDictionary.ContainsKey(playerTTTrain.Name))
                    NameDictionary.Add(playerTTTrain.Name, playerTTTrain);
            }
        }

        public void Stop()
        {
            Log?.AbortJournalPlayback();
            if (MultiPlayerManager.IsMultiPlayer())
                MultiPlayerManager.Stop();
        }

        public async ValueTask<SimulatorSaveState> Snapshot()
        {
            AI.BeforeSnapshot();
            return await CaptureSnapshotAsync().ConfigureAwait(false);
        }

        internal async ValueTask<SimulatorSaveState> CaptureSnapshotAsync()
        {
            return new SimulatorSaveState()
            {
                ClockTime = ClockTime,
                PlayerIsInCab = PlayerIsInCab,
                AdvancedAdhesionEnabled = AdvancedAdhesionEnabled,
                Season = Season,
                Weather = WeatherType,
                WeatherFile = UserWeatherFile,
                TimetableFile = timeTableFile,
                SignalEnvironmentSaveState = await SignalEnvironment.Snapshot().ConfigureAwait(false),
                MovingTables = await MovingTables.SnapshotImmutableArray<MovingTableSaveState, MovingTable>().ConfigureAwait(false),
                ActiveMovingTable = MovingTables.IndexOf(ActiveMovingTable),
                Activity = ActivityRun == null ? null : await ActivityRun.Snapshot().ConfigureAwait(false),
                Trains = await SaveTrains().ConfigureAwait(false),
                TimetableTrains = await AI.AITrains.SnapshotImmutableArray<TrainSaveState, Train>().ConfigureAwait(false),
                TimetableStartTrains = await AI.StartList.SnapshotImmutableArray<TrainSaveState, Train>().ConfigureAwait(false),
                TimetableAutoGeneratedTrains = await AI.AutoGenTrains.SnapshotImmutableArray<TrainSaveState, Train>().ConfigureAwait(false),
                ContainerStations = await ContainerManager.CaptureStationsAsync().ConfigureAwait(false),
                TimeTablePools = SaveStateMap<string, TimetablePoolSaveState>.Capture(await PoolHolder.Pools
                    .SnapshotDictionary<TimetablePoolSaveState, TimetablePool, string>().ConfigureAwait(false)),
            };
        }

        public void BeforeRestore(string path, in WorldLocation initialLocation)
        {
            PathName = path;
            InitialLocation = initialLocation;
        }

        public ValueTask Restore(SimulatorSaveState saveState) => Restore(saveState, null, default, null);

        internal ImportedSaveAssets ImportedSaveAssets { get; private set; }

        /// <summary>Restores an imported standalone snapshot using assets from the selected local route and content folder.</summary>
        public async ValueTask RestoreImportedSaveAsync(SimulatorSaveState saveState)
        {
            ImportedSaveAssets = new ImportedSaveAssets(RouteFolder);
            try
            {
                await Restore(saveState).ConfigureAwait(false);
            }
            finally
            {
                ImportedSaveAssets = null;
            }
        }

        internal async ValueTask Restore(SimulatorSaveState saveState, double? retainedGameTime, ImmutableArray<ImmutableArray<Direction>> occupationDirections, JournalSignalCheckpoint signalCheckpoint)
        {
            ArgumentNullException.ThrowIfNull(saveState, nameof(saveState));

            FreightAnimationDiscrete.FreightAnimNeedsInitialization = false;

            ClockTime = saveState.ClockTime;
            if (retainedGameTime.HasValue)
                GameTime = retainedGameTime.Value;
            PlayerIsInCab = saveState.PlayerIsInCab.GetValueOrDefault();
            advancedAdhesionOverride = saveState.AdvancedAdhesionEnabled ?? advancedAdhesionOverride;
            Season = saveState.Season;
            WeatherType = saveState.Weather;
            if (ImportedSaveAssets == null)
            {
                UserWeatherFile = saveState.WeatherFile;
                timeTableFile = saveState.TimetableFile;
            }
            else
            {
                if (string.IsNullOrEmpty(timeTableFile) != string.IsNullOrEmpty(saveState.TimetableFile))
                    throw new InvalidDataException("The imported snapshot does not match the selected timetable mode.");
                // A timetable launch has already resolved its local timetable from the saved selections.
                UserWeatherFile = string.IsNullOrEmpty(saveState.WeatherFile) ? saveState.WeatherFile : ImportedSaveAssets.ResolveWeather(saveState.WeatherFile);
            }
            TimetableMode = !string.IsNullOrEmpty(timeTableFile);

            SignalEnvironment = new SignalEnvironment(false, CancellationToken.None);
            if (signalCheckpoint != null && (SignalEnvironment.UsesScriptedSignals || !JournalSignalTopology.Capture(SignalEnvironment).AsSpan().SequenceEqual(signalCheckpoint.TopologyDigest.AsSpan())))
                throw new InvalidDataException("Cannot restore the journal baseline: route signal topology has changed.");
            await SignalEnvironment.Restore(saveState.SignalEnvironmentSaveState, occupationDirections).ConfigureAwait(false);

            PoolHolder = new Poolholder();
            await PoolHolder.Pools.RestoreDictionaryCreateNewInstances(saveState.TimeTablePools?.ToDictionary(), PoolHolder).ConfigureAwait(false);

            MovingTables.AddRange(MovingTableFile.ReadTurntableFile(Path.Combine(RouteFolder.OpenRailsRouteFolder, "turntables.dat")));
            if (TimetableMode && !saveState.MovingTables.IsDefaultOrEmpty &&
                !MovingTables.Select(table => table.UID).SequenceEqual(saveState.MovingTables.Select(table => table.Index)))
                throw new InvalidDataException("Cannot restore timetable moving tables: the route table order or identities have changed.");

            if (MovingTables.Count > 0)
            {
                ILookup<int, MovingTableSaveState> savedTablesByUid = (saveState.MovingTables.IsDefault ? ImmutableArray<MovingTableSaveState>.Empty : saveState.MovingTables).ToLookup(table => table.Index);
                foreach (IGrouping<int, MovingTable> tablesWithUid in MovingTables.GroupBy(table => table.UID))
                {
                    MovingTableSaveState[] savedTables = savedTablesByUid[tablesWithUid.Key].ToArray();
                    // Older snapshots have only a tile-local UID. Never guess which bridge owns the state.
                    if (savedTables.Length != 1 || tablesWithUid.Count() != 1)
                        throw new InvalidDataException($"Cannot uniquely match saved moving table UID {tablesWithUid.Key} to the route.");
                    await tablesWithUid.Single().Restore(savedTables[0]).ConfigureAwait(false);
                }
            }

            ActiveMovingTable = saveState.ActiveMovingTable >= 0 && saveState.ActiveMovingTable < MovingTables.Count ? MovingTables[saveState.ActiveMovingTable] : null;
            if (ActivityRun != null && saveState.Activity != null)
            {
                await ActivityRun.Restore(saveState.Activity).ConfigureAwait(false);
            }
            await ContainerManager.RestoreStationsAsync(saveState.ContainerStations).ConfigureAwait(false);

            Trains = new TrainList(this);
            ImmutableArray<TrainSaveState> activeAiStates = saveState.TimetableTrains;
            int sharedPlayerIndex = -1;
            if (TimetableMode && !saveState.Trains.IsDefaultOrEmpty && !activeAiStates.IsDefaultOrEmpty)
            {
                TrainSaveState player = saveState.Trains.FirstOrDefault(state => state?.TrainNumber == 0);
                TrainSaveState aiPlayer = activeAiStates.FirstOrDefault(state => state?.TrainNumber == 0);
                if (player != null && aiPlayer != null)
                {
                    if (player.TimetableTrainSaveState == null || aiPlayer.TimetableTrainSaveState == null ||
                        player.AiTrainSaveState == null || aiPlayer.AiTrainSaveState == null ||
                        player.TrainType != aiPlayer.TrainType || !StringComparer.OrdinalIgnoreCase.Equals(player.TrainName, aiPlayer.TrainName) ||
                        player.TimetableTrainSaveState.OriginalAiTrainNumber != aiPlayer.TimetableTrainSaveState.OriginalAiTrainNumber)
                        throw new InvalidDataException("Conflicting active timetable train identity for number 0.");

                    // Restore the player only once; the AI roster also owns that same runtime object.
                    sharedPlayerIndex = activeAiStates.IndexOf(aiPlayer);
                    activeAiStates = activeAiStates.RemoveAt(sharedPlayerIndex);
                }
            }
            await Trains.RestoreCollectionCreateNewItems(saveState.Trains, this).ConfigureAwait(false);
            AI ??= new AI(this);
            await AI.AITrains.RestoreCollectionCreateNewItems(activeAiStates, this).ConfigureAwait(false);
            await AI.StartList.RestoreCollectionCreateNewItems(saveState.TimetableStartTrains, this).ConfigureAwait(false);
            StartReference.AddRange(AI.StartList.Select(t => t.Number));
            await AI.AutoGenTrains.RestoreCollectionCreateNewItems(saveState.TimetableAutoGeneratedTrains, this).ConfigureAwait(false);
            foreach (AITrain train in AI.AutoGenTrains)
                AutoGenDictionary.Add(train.Number, train);
            TTTrain sharedPlayer = sharedPlayerIndex >= 0 ? (TTTrain)Trains.Find(train => train.Number == 0) : null;
            Trains.AddRange(AI.AITrains);
            if (sharedPlayer != null)
                AI.AITrains.Insert(sharedPlayerIndex, sharedPlayer);

            if (PlayerLocomotive?.Train is AITrain aiTrain)
                aiTrain.AI = AI;

            // find player train
            foreach (Train train in Trains)
            {
                TrainDictionary.TryAdd(train.Number, train);
                NameDictionary.TryAdd(train.Name, train);
                if (train.TrainType == TrainType.Player || train.TrainType == TrainType.AiPlayerDriven || train.TrainType == TrainType.AiPlayerHosting)
                {
                    // restore signal references depending on state
                    if (train.ControlMode == TrainControlMode.Explorer)
                    {
                        train.RestoreExplorerMode();
                    }
                    else if (train.ControlMode == TrainControlMode.Manual)
                    {
                        train.RestoreManualMode();
                    }
                    else if (train.TrainType == TrainType.Player)
                    {
                        train.InitializeSignals(true);
                    }
                }
            }

            // in timetable mode : find player train and place it in Simulator.Trains on position 0.
            if (TimetableMode)
            {
                int playerIndex = -1;
                for (int i = 0; i < Trains.Count && playerIndex < 0; i++)
                {
                    if (Trains[i].Number == 0)
                    {
                        playerIndex = i;
                    }
                }

                if (playerIndex > 0)
                {
                    (Trains[0], Trains[playerIndex]) = (Trains[playerIndex], Trains[0]);
                }

                if (PlayerLocomotive?.Train != Trains[0])
                    PlayerLocomotive = Trains[0].LeadLocomotive;
                if (Trains[0] is TTTrain timetablePlayer)
                    timetablePlayer.AI = AI;
            }

            // Find original player train
            OriginalPlayerTrain = Trains.Find(item => item.Number == 0);
            OriginalPlayerTrain ??= AI.AITrains.Where(item => item.Number == 0).FirstOrDefault();

            foreach (MovingTable table in MovingTables)
                table.RestoreTrainOccupants(Trains);
            foreach (TTTrain train in Trains.OfType<TTTrain>())
                train.ActiveTurntable?.BindRestoredTable(this);

            SignalEnvironment.RestoreTrains(Trains, signalCheckpoint?.OwnerDirections ?? default, signalCheckpoint == null);
            if (signalCheckpoint == null)
                SignalEnvironment.Update(true);
            else
                SignalEnvironment.RestoreJournalSignalState(signalCheckpoint.RuntimeStates, signalCheckpoint.UpdateCursor);
            LevelCrossings = new LevelCrossings();
        }

        private Train InitializeTrains(CancellationToken cancellationToken)
        {
            Train playerTrain = InitializePlayerTrain();
            InitializeStaticConsists();
            AI = new AI(this, ClockTime, cancellationToken);
            if (playerTrain != null)
            {
                _ = playerTrain.PostInit();
                TrainDictionary.Add(playerTrain.Number, playerTrain);
                NameDictionary.Add(playerTrain.Name, playerTrain);
            }
            return (playerTrain);
        }

        private AITrain InitializeAPTrains(CancellationToken cancellationToken)
        {
            AITrain playerTrain = InitializeAPPlayerTrain();
            InitializeStaticConsists();
            AI = new AI(this, ClockTime, cancellationToken);
            playerTrain.AI = AI;
            if (playerTrain != null)
            {
                bool validPosition = playerTrain.PostInit();  // place player train after pre-running of AI trains
                if (validPosition)
                    PreUpdate = false;
                if (playerTrain.InitialSpeed > 0 && playerTrain.MovementState != AiMovementState.StationStop)
                {
                    playerTrain.InitializeMoving();
                    playerTrain.MovementState = AiMovementState.Braking;
                }
                else if (playerTrain.InitialSpeed == 0)
                    playerTrain.InitializeBrakes();
            }
            return (playerTrain);
        }


        /// <summary>
        /// Which locomotive does the activity specified for the player.
        /// </summary>
        public MSTSLocomotive InitialPlayerLocomotive()
        {
            Train playerTrain = Trains[0];    // we install the player train first
            PlayerLocomotive = SetPlayerLocomotive(playerTrain);
            return PlayerLocomotive;
        }

        internal static MSTSLocomotive SetPlayerLocomotive(Train playerTrain)
        {
            MSTSLocomotive playerLocomotive = null;
            foreach (TrainCar car in playerTrain.Cars)
                if (car is MSTSLocomotive locomotive)  // first loco is the one the player drives
                {
                    playerLocomotive = locomotive;
                    playerTrain.LeadLocomotive = locomotive;
                    playerTrain.InitializeBrakes();
                    playerLocomotive.LocalThrottlePercent = playerTrain.AITrainThrottlePercent;
                    break;
                }
            return playerLocomotive ?? throw new InvalidDataException("Can't find player locomotive in activity");
        }

        /// <summary>
        /// Gets path and consist of player train in multiplayer resume in activity
        /// </summary>
        public async Task SetPathAndConsist()
        {
            ServiceFile srvFile = new ServiceFile(RouteFolder.ServiceFile(ActivityFile.Activity.PlayerServices.Name));
            ConsistFileName = RouteFolder.ContentFolder.ConsistFile(srvFile.TrainConfig);
            PlayerPath = await RouteModel.PathModel(srvFile.PathId.Trim(), CancellationToken.None).ConfigureAwait(false);
        }

        /// <summary>
        /// Convert and elapsed real time into clock time based on simulator
        /// running speed and paused state.
        /// </summary>
        public double GetElapsedClockSeconds(double elapsedRealSeconds)
        {
            return elapsedRealSeconds * (GamePaused ? 0 : GameSpeed);
        }

        /// <summary>
        /// Update the simulator state 
        /// elapsedClockSeconds represents the time since the last call to Simulator.Update
        /// Executes in the UpdaterProcess thread.
        /// </summary>
        public ReplayUpdateResult Update(double elapsedClockSeconds)
        {
            return Update(elapsedClockSeconds, ReplayWaitMode.Accelerated);
        }

        /// <summary>Advances native state at replay command boundaries, retaining unconsumed accepted time.</summary>
        public ReplayUpdateResult Update(double elapsedClockSeconds, ReplayWaitMode waitMode)
        {
            return Log.Update(elapsedClockSeconds, waitMode, nativeUpdate);
        }

        private void UpdateNative(double elapsedClockSeconds)
        {
            // Advance the times.
            GameTime += elapsedClockSeconds;
            ClockTime += elapsedClockSeconds;

            // Check if there is a request to switch to another played train

            if (TrainSwitcher.ClickedSelectedAsPlayer && !playerSwitchOngoing)
                StartSwitchPlayerTrain();
            if (playerSwitchOngoing)
            {
                // We need to check whether the player locomotive has loaded before we complete the train switch.
                if (!OnQueryCarViewerLoaded(PlayerLocomotive))
                    return;
                CompleteSwitchPlayerTrain();
            }

            // Must be done before trains so that during turntable rotation train follows it
            ActiveMovingTable?.Update();

            // Represent conditions at the specified clock time.
            List<Train> movingTrains = new List<Train>();

            if (PlayerLocomotive != null)
            {
                movingTrains.Add(PlayerLocomotive.Train);
                if (PlayerLocomotive.Train.LeadLocomotive != null
                    && PlayerLocomotive.Train.TrainType != TrainType.AiPlayerHosting
                    && !string.Equals(PlayerLocomotive.Train.LeadLocomotive.CarID, PlayerLocomotive.CarID, StringComparison.OrdinalIgnoreCase)
                    && !MultiPlayerManager.IsMultiPlayer())
                {
                    PlayerLocomotive = PlayerLocomotive.Train.LeadLocomotive;
                }
            }

            foreach (Train train in Trains)
            {
                if ((train.SpeedMpS != 0 || (train.ControlMode == TrainControlMode.Explorer && train.TrainType == TrainType.Remote && MultiPlayerManager.IsServer())) &&
                    !(train is AITrain) && !(train is TTTrain) &&
                    (PlayerLocomotive == null || train != PlayerLocomotive.Train))
                {
                    movingTrains.Add(train);
                }
            }

            foreach (Train train in movingTrains)
            {
                if (MultiPlayerManager.IsMultiPlayer())
                {
                    try
                    {
                        if (train.TrainType != TrainType.AiPlayerHosting)
                            train.Update(elapsedClockSeconds, false);
                        else
                            ((AITrain)train).AIUpdate(elapsedClockSeconds, ClockTime, false);
                    }
                    catch (Exception e) when (e is Exception) 
                    { 
                        Trace.TraceWarning(e.Message); 
                    }
                }
                else if (train.TrainType != TrainType.AiPlayerHosting)
                {
                    train.Update(elapsedClockSeconds, false);
                }
                else
                {
                    ((AITrain)train).AIUpdate(elapsedClockSeconds, ClockTime, false);
                }
            }

            if (!TimetableMode)
            {
                if (MultiPlayerManager.MultiplayerState != MultiplayerState.Client)
                {
                    foreach (Train train in movingTrains)
                    {
                        CheckForCoupling(train, elapsedClockSeconds);
                    }
                }
                else if (PlayerLocomotive != null)
                {
                    CheckForCoupling(PlayerLocomotive.Train, elapsedClockSeconds);
                }
            }

            if (MultiPlayerManager.MultiplayerState != MultiplayerState.Client)
                SignalEnvironment?.Update(false);

            if (AI != null)
            {
                if (TimetableMode)
                {
                    AI.TimetableUpdate(elapsedClockSeconds);
                }
                else
                {
                    AI.ActivityUpdate(elapsedClockSeconds);
                }
            }

            LevelCrossings?.Update(elapsedClockSeconds);
            ActivityRun?.Update();
            HazardManager?.Update(elapsedClockSeconds);
            FuelManager.Update();
            ContainerManager.Update();
            ActivityEvaluation.Instance.Update();
        }

        internal void SetWeather(WeatherType weather, SeasonType season)
        {
            WeatherType = weather;
            Season = season;

            WeatherChanged?.Invoke(this, EventArgs.Empty);
        }

        private void FinishFrontCoupling(Train drivenTrain, Train train, MSTSLocomotive lead, bool sameDirection)
        {
            drivenTrain.LeadLocomotive = lead;
            drivenTrain.CalculatePositionOfCars();
            FinishCoupling(drivenTrain, train, true, sameDirection);
        }

        private void FinishRearCoupling(Train drivenTrain, Train train, bool sameDirection)
        {
            drivenTrain.RepositionRearTraveller();
            FinishCoupling(drivenTrain, train, false, sameDirection);
        }

        private void FinishCoupling(Train drivenTrain, Train train, bool coupleToFront, bool sameDirection)
        {
            // if coupled train was on turntable and static, remove it from list of trains on turntable
            if (ActiveMovingTable != null && ActiveMovingTable.TrainsOnMovingTable.Count != 0)
            {
                foreach (TrainOnMovingTable trainOnMovingTable in ActiveMovingTable.TrainsOnMovingTable)
                {
                    if (trainOnMovingTable.Train.Number == train.Number)
                    {
                        ActiveMovingTable.TrainsOnMovingTable.Remove(trainOnMovingTable);
                        break;
                    }
                }
            }
            if (train.TrainType == TrainType.Ai && (((AITrain)train).UncondAttach ||
                train.TCRoute.ActiveSubPath < train.TCRoute.TCRouteSubpaths.Count - 1 || train.ValidRoutes[Direction.Forward].Count > 5))
            {
                if (((drivenTrain.TCRoute != null && drivenTrain.TCRoute.ActiveSubPath == drivenTrain.TCRoute.TCRouteSubpaths.Count - 1 &&
                    drivenTrain.ValidRoutes[Direction.Forward].Count < 5) || (drivenTrain is AITrain aiTrain && aiTrain.UncondAttach)) && drivenTrain != OriginalPlayerTrain)
                {
                    // Switch to the attached train as the one where we are now is at the end of its life
                    TrainSwitcher.PickedTrainFromList = train;
                    TrainSwitcher.ClickedTrainFromList = true;
                    train.TrainType = TrainType.AiPlayerHosting;
                    Confirmer.Message(ConfirmLevel.Information, Catalog.GetString("Player train has been included into train {0} service {1}, that automatically becomes the new player train",
                        train.Number, train.Name));
                    train.Cars.Clear();
                    if (sameDirection)
                    {
                        foreach (TrainCar car in drivenTrain.Cars)
                        {
                            train.Cars.Add(car);
                            car.Train = train;
                        }
                    }
                    else
                    {
                        for (int i = drivenTrain.Cars.Count - 1; i >= 0; --i)
                        {
                            TrainCar car = drivenTrain.Cars[i];
                            train.Cars.Add(car);
                            car.Train = train;
                            car.Flipped = !car.Flipped;
                        }
                        if (drivenTrain.LeadLocomotiveIndex != -1)
                            train.LeadLocomotiveIndex = train.Cars.Count - drivenTrain.LeadLocomotiveIndex - 1;
                    }
                    drivenTrain.Cars.Clear();
                    AI.TrainsToRemoveFromAI.Add((AITrain)train);
                    PlayerLocomotive = SetPlayerLocomotive(train);
                    (train as AITrain).SwitchToPlayerControl();
                    OnPlayerLocomotiveChanged();
                    if (drivenTrain.TCRoute.ActiveSubPath == drivenTrain.TCRoute.TCRouteSubpaths.Count - 1 && drivenTrain.ValidRoutes[Direction.Forward].Count < 5)
                    {
                        (drivenTrain as AITrain).RemoveTrain();
                        train.UpdateTrackActionsCoupling(coupleToFront);
                        return;
                    }
                    // if there is just here a reversal point, increment subpath in order to be in accordance with train
                    int ppTCSectionIndex = drivenTrain.PresentPosition[Direction.Forward].TrackCircuitSectionIndex;
                    if (ppTCSectionIndex == drivenTrain.TCRoute.TCRouteSubpaths[drivenTrain.TCRoute.ActiveSubPath][^1].TrackCircuitSection.Index)
                        Train.IncrementSubpath(drivenTrain);
                    // doubled check in case of double reverse point.
                    if (ppTCSectionIndex == drivenTrain.TCRoute.TCRouteSubpaths[drivenTrain.TCRoute.ActiveSubPath][^1].TrackCircuitSection.Index)
                        Train.IncrementSubpath(drivenTrain);
                    (train, drivenTrain) = (drivenTrain, train);
                    AI.AITrains.Add(train as AITrain);
                }
                else
                {
                    int ppTCSectionIndex = train.PresentPosition[Direction.Forward].TrackCircuitSectionIndex;
                    if (ppTCSectionIndex == train.TCRoute.TCRouteSubpaths[train.TCRoute.ActiveSubPath][^1].TrackCircuitSection.Index)
                        Train.IncrementSubpath(train);
                    // doubled check in case of double reverse point.
                    if (ppTCSectionIndex == train.TCRoute.TCRouteSubpaths[train.TCRoute.ActiveSubPath][^1].TrackCircuitSection.Index)
                        Train.IncrementSubpath(train);
                }
                train.IncorporatingTrain = drivenTrain;
                train.IncorporatingTrainNo = drivenTrain.Number;
                ((AITrain)train).SuspendTrain(drivenTrain);
                drivenTrain.IncorporatedTrainNo = train.Number;
                if (MultiPlayerManager.IsMultiPlayer())
                    MultiPlayerManager.Broadcast(new TrainCoupleMessage(drivenTrain, train));
            }
            else
            {
                train.RemoveFromTrack();
                if (train.TrainType != TrainType.AiIncorporated)
                {
                    Trains.Remove(train);
                    TrainDictionary.Remove(train.Number);
                    NameDictionary.Remove(train.Name);
                }
                if (MultiPlayerManager.IsMultiPlayer())
                    MultiPlayerManager.Broadcast(new TrainCoupleMessage(drivenTrain, train));
            }
            train.UncoupledFrom?.UncoupledFrom = null;

            if (PlayerLocomotive?.Train == train)
            {
                drivenTrain.AITrainThrottlePercent = train.AITrainThrottlePercent;
                drivenTrain.AITrainBrakePercent = train.AITrainBrakePercent;
                drivenTrain.LeadLocomotive = PlayerLocomotive;
            }

            drivenTrain.UpdateTrackActionsCoupling(coupleToFront);
            AI.TrainListChanged = true;
        }

        private static void UpdateUncoupled(Train drivenTrain, Train train, float d1, float d2, bool rear)
        {
            if (train == drivenTrain.UncoupledFrom && d1 > .5 && d2 > .5)
            {
                WorldLocation selfLoc = rear ? drivenTrain.RearLocation : drivenTrain.FrontLocation;
                float selfHeading = rear ? drivenTrain.RearHeading : drivenTrain.FrontHeading;
                float d3 = OverlapDistance(in selfLoc, selfHeading, train.FrontLocation, rear);
                float d4 = OverlapDistance(in selfLoc, selfHeading, train.RearLocation, rear);
                if (d3 > .5 && d4 > .5)
                {
                    train.UncoupledFrom = null;
                    drivenTrain.UncoupledFrom = null;
                }
            }
        }

        /// <summary>
        /// Computes <see cref="CouplingGeometry.OverlapDistanceM"/> using the convenience properties.
        /// </summary>
        private static float OverlapDistance(
            in WorldLocation selfLoc, float selfHeading,
            in WorldLocation otherLoc,
            bool rear)
        {
            return CouplingGeometry.OverlapDistanceM(in selfLoc, selfHeading, in otherLoc, rear);
        }

        /// <summary>
        /// Computes <see cref="CouplingGeometry.RoughOverlapDistanceM"/> using the convenience properties.
        /// </summary>
        private static float RoughOverlapDistance(
            in WorldLocation selfLoc, float selfHeading,
            in WorldLocation otherLoc,
            in WorldLocation farSelfLoc,
            in WorldLocation farOtherLoc,
            float lengthSelf, float lengthOther, bool rear)
        {
            return CouplingGeometry.RoughOverlapDistanceM(
                in selfLoc, selfHeading, in otherLoc, in farSelfLoc, in farOtherLoc,
                lengthSelf, lengthOther, rear);
        }

        /// <summary>
        /// Scan other trains
        /// </summary>
        private void CheckForCoupling(Train drivenTrain, double elapsedClockSeconds)
        {
            if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.IsServer())
                return; //in Multiplayer mode, server will check coupling, client will get message and do things
            if (drivenTrain.SpeedMpS < 0)
            {
                foreach (Train train in Trains)
                    if (train != drivenTrain && train.TrainType != TrainType.AiIncorporated)
                    {
                        //avoid coupling of player train with other players train
                        if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.TrainOK2Couple(drivenTrain, train))
                            continue;

                        float d1 = OverlapDistance(drivenTrain.RearLocation, drivenTrain.RearHeading, train.FrontLocation, true);
                        // Give another try if multiplayer
                        if (d1 >= 0 && drivenTrain.TrainType == TrainType.Remote &&
                            drivenTrain.PresentPosition[Direction.Backward].TrackCircuitSectionIndex == train.PresentPosition[Direction.Forward].TrackCircuitSectionIndex && drivenTrain.PresentPosition[Direction.Backward].TrackCircuitSectionIndex != -1)
                            d1 = RoughOverlapDistance(drivenTrain.RearLocation, drivenTrain.RearHeading, train.FrontLocation, drivenTrain.FrontLocation, train.RearLocation, drivenTrain.Length, train.Length, true);
                        if (d1 < 0)
                        {
                            if (train == drivenTrain.UncoupledFrom)
                            {
                                if (drivenTrain.SpeedMpS < train.SpeedMpS)
                                    drivenTrain.SetCoupleSpeed(train, 1);
                                drivenTrain.CalculatePositionOfCars(elapsedClockSeconds, -d1);
                                return;
                            }
                            // couple my rear to front of train
                            //drivenTrain.SetCoupleSpeed(train, 1);
                            drivenTrain.LastCar.SignalEvent(TrainEvent.Couple);
                            if (drivenTrain.SpeedMpS > 1.5)
                                ActivityEvaluation.Instance.OverSpeedCoupling++;

                            foreach (TrainCar car in train.Cars)
                            {
                                drivenTrain.Cars.Add(car);
                                car.Train = drivenTrain;
                            }
                            FinishRearCoupling(drivenTrain, train, true);
                            return;
                        }
                        float d2 = OverlapDistance(drivenTrain.RearLocation, drivenTrain.RearHeading, train.RearLocation, true);
                        // Give another try if multiplayer
                        if (d2 >= 0 && drivenTrain.TrainType == TrainType.Remote &&
                            drivenTrain.PresentPosition[Direction.Backward].TrackCircuitSectionIndex == train.PresentPosition[Direction.Backward].TrackCircuitSectionIndex && drivenTrain.PresentPosition[Direction.Backward].TrackCircuitSectionIndex != -1)
                            d2 = RoughOverlapDistance(drivenTrain.RearLocation, drivenTrain.RearHeading, train.RearLocation, drivenTrain.FrontLocation, train.FrontLocation, drivenTrain.Length, train.Length, true);
                        if (d2 < 0)
                        {
                            if (train == drivenTrain.UncoupledFrom)
                            {
                                if (drivenTrain.SpeedMpS < -train.SpeedMpS)
                                    drivenTrain.SetCoupleSpeed(train, 11);
                                drivenTrain.CalculatePositionOfCars(elapsedClockSeconds, -d2);
                                return;
                            }
                            // couple my rear to rear of train
                            //drivenTrain.SetCoupleSpeed(train, -1);
                            drivenTrain.LastCar.SignalEvent(TrainEvent.Couple);
                            if (drivenTrain.SpeedMpS > 1.5)
                                ActivityEvaluation.Instance.OverSpeedCoupling++;

                            for (int i = train.Cars.Count - 1; i >= 0; --i)
                            {
                                TrainCar car = train.Cars[i];
                                drivenTrain.Cars.Add(car);
                                car.Train = drivenTrain;
                                car.Flipped = !car.Flipped;
                            }
                            FinishRearCoupling(drivenTrain, train, false);
                            return;
                        }
                        UpdateUncoupled(drivenTrain, train, d1, d2, false);
                    }
            }
            else if (drivenTrain.SpeedMpS > 0)
            {
                foreach (Train train in Trains)
                    if (train != drivenTrain && train.TrainType != TrainType.AiIncorporated)
                    {
                        //avoid coupling of player train with other players train if it is too short alived (e.g, when a train is just spawned, it may overlap with another train)
                        if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.TrainOK2Couple(drivenTrain, train))
                            continue;
                        //	{
                        //		if ((MPManager.Instance().FindPlayerTrain(train) && drivenTrain == PlayerLocomotive.Train) || (MPManager.Instance().FindPlayerTrain(drivenTrain) && train == PlayerLocomotive.Train)) continue;
                        //		if ((MPManager.Instance().FindPlayerTrain(train) && MPManager.Instance().FindPlayerTrain(drivenTrain))) continue; //if both are player-controlled trains
                        //	}
                        float d1 = OverlapDistance(drivenTrain.FrontLocation, drivenTrain.FrontHeading, train.RearLocation, false);
                        // Give another try if multiplayer
                        if (d1 >= 0 && drivenTrain.TrainType == TrainType.Remote &&
                            drivenTrain.PresentPosition[Direction.Forward].TrackCircuitSectionIndex == train.PresentPosition[Direction.Backward].TrackCircuitSectionIndex && drivenTrain.PresentPosition[Direction.Forward].TrackCircuitSectionIndex != -1)
                            d1 = RoughOverlapDistance(drivenTrain.FrontLocation, drivenTrain.FrontHeading, train.RearLocation, drivenTrain.RearLocation, train.FrontLocation, drivenTrain.Length, train.Length, false);
                        if (d1 < 0)
                        {
                            if (train == drivenTrain.UncoupledFrom)
                            {
                                if (drivenTrain.SpeedMpS > train.SpeedMpS)
                                    drivenTrain.SetCoupleSpeed(train, 1);
                                drivenTrain.CalculatePositionOfCars(elapsedClockSeconds, d1);
                                return;
                            }
                            // couple my front to rear of train
                            //drivenTrain.SetCoupleSpeed(train, 1);

                            MSTSLocomotive lead = drivenTrain.LeadLocomotive;
                            if (lead == null)
                            {//Like Rear coupling with changed data  
                                _ = train.LeadLocomotive;
                                train.LastCar.SignalEvent(TrainEvent.Couple);
                                if (drivenTrain.SpeedMpS > 1.5)
                                    ActivityEvaluation.Instance.OverSpeedCoupling++;

                                for (int i = 0; i < drivenTrain.Cars.Count; ++i)
                                {
                                    TrainCar car = drivenTrain.Cars[i];
                                    train.Cars.Add(car);
                                    car.Train = train;
                                }
                                //Rear coupling
                                FinishRearCoupling(train, drivenTrain, false);
                            }
                            else
                            {
                                drivenTrain.FirstCar.SignalEvent(TrainEvent.Couple);
                                if (drivenTrain.SpeedMpS > 1.5)
                                    ActivityEvaluation.Instance.OverSpeedCoupling++;

                                lead = drivenTrain.LeadLocomotive;
                                for (int i = 0; i < train.Cars.Count; ++i)
                                {
                                    TrainCar car = train.Cars[i];
                                    drivenTrain.Cars.Insert(i, car);
                                    car.Train = drivenTrain;
                                }
                                if (drivenTrain.LeadLocomotiveIndex >= 0)
                                    drivenTrain.LeadLocomotiveIndex += train.Cars.Count;
                                FinishFrontCoupling(drivenTrain, train, lead, true);
                            }
                            return;
                        }
                        float d2 = OverlapDistance(drivenTrain.FrontLocation, drivenTrain.FrontHeading, train.FrontLocation, false);
                        // Give another try if multiplayer
                        if (d2 >= 0 && drivenTrain.TrainType == TrainType.Remote &&
                            drivenTrain.PresentPosition[Direction.Forward].TrackCircuitSectionIndex == train.PresentPosition[Direction.Forward].TrackCircuitSectionIndex && drivenTrain.PresentPosition[Direction.Forward].TrackCircuitSectionIndex != -1)
                            d2 = RoughOverlapDistance(drivenTrain.FrontLocation, drivenTrain.FrontHeading, train.FrontLocation, drivenTrain.RearLocation, train.RearLocation, drivenTrain.Length, train.Length, false);
                        if (d2 < 0)
                        {
                            if (train == drivenTrain.UncoupledFrom)
                            {
                                if (drivenTrain.SpeedMpS > -train.SpeedMpS)
                                    drivenTrain.SetCoupleSpeed(train, -1);
                                drivenTrain.CalculatePositionOfCars(elapsedClockSeconds, d2);
                                return;
                            }
                            // couple my front to front of train
                            //drivenTrain.SetCoupleSpeed(train, -1);
                            drivenTrain.FirstCar.SignalEvent(TrainEvent.Couple);
                            if (drivenTrain.SpeedMpS > 1.5)
                                ActivityEvaluation.Instance.OverSpeedCoupling++;

                            MSTSLocomotive lead = drivenTrain.LeadLocomotive;
                            for (int i = 0; i < train.Cars.Count; ++i)
                            {
                                TrainCar car = train.Cars[i];
                                drivenTrain.Cars.Insert(0, car);
                                car.Train = drivenTrain;
                                car.Flipped = !car.Flipped;
                            }
                            if (drivenTrain.LeadLocomotiveIndex >= 0)
                                drivenTrain.LeadLocomotiveIndex += train.Cars.Count;
                            FinishFrontCoupling(drivenTrain, train, lead, false);
                            return;
                        }

                        UpdateUncoupled(drivenTrain, train, d1, d2, true);
                    }
            }
        }

        private Train InitializePlayerTrain()
        {

            Debug.Assert(Trains != null, "Cannot InitializePlayerTrain() without Simulator.Trains.");
            // set up the player locomotive

            Train train = new Train
            {
                TrainType = TrainType.Player,
                Number = 0,
                Name = "PLAYER"
            };

            string playerServiceFileName;
            ServiceFile serviceFile;

            playerServiceFileName = Path.GetFileNameWithoutExtension(exploreConsist);
            serviceFile = new ServiceFile(playerServiceFileName, playerServiceFileName, PlayerPath);

            ConsistFileName = RouteFolder.ContentFolder.ConsistFile(serviceFile.TrainConfig);
            OriginalPlayerTrain = train;

            train.IsTilting = ConsistFileName.Contains("tilted", StringComparison.OrdinalIgnoreCase);

            PlayerPath ??= Task.Run(async () => await RouteModel.PathModel(serviceFile.PathId.Trim(), CancellationToken.None).ConfigureAwait(false)).Result;
            AIPath aiPath = new AIPath(PlayerPath, TimetableMode);
            PathName = aiPath.PathName;

            if (aiPath.Nodes == null)
            {
                throw new InvalidDataException($"Broken path {PlayerPath?.Hierarchy() ?? RouteFolder.PathFile(serviceFile.PathId)} for Player train - activity cannot be started");
            }

            // place rear of train on starting location of aiPath.
            train.RearTrackTraveller = aiPath.CreateInitialTraveller();

            ConsistFile conFile = new ConsistFile(ConsistFileName);
            ExploreConsistName = conFile.Name;
            CurveDurability = conFile.Train.Durability;   // Finds curve durability of consist based upon the value in consist file
            train.TcsParametersFileName = conFile.Train.TcsParametersFileName;

            // add wagons
            foreach (Wagon wagon in conFile.Train.Wagons)
            {
                string wagonFilePath = RouteFolder.ContentFolder.WagonFile(wagon.Folder, wagon.Name);
                if (wagon.IsEngine)
                    wagonFilePath = Path.ChangeExtension(wagonFilePath, ".eng");
                else if (wagon.IsEOT)
                {
                    string wagonFolder = Path.Combine(RouteFolder.ContentFolder.Folder, "trains\\orts_eot", wagon.Folder);
                    wagonFilePath = wagonFolder + @"\" + wagon.Name + ".eot";
                }

                if (!File.Exists(wagonFilePath))
                {
                    // First wagon is the player's loco and required, so issue a fatal error message
                    if (wagon == conFile.Train.Wagons[0])
                        Trace.TraceError("Player's locomotive {0} cannot be loaded in {1}", wagonFilePath, ConsistFileName);
                    Trace.TraceWarning($"Ignored missing {(wagon.IsEngine ? "engine" : "wagon")} {wagonFilePath} in consist {ConsistFileName}");
                    continue;
                }

                try
                {
                    TrainCar car = RollingStock.Load(train, wagonFilePath);
                    car.Flipped = wagon.Flip;
                    car.UiD = wagon.UiD;
                    if (MultiPlayerManager.IsMultiPlayer())
                        car.CarID = MultiPlayerManager.UserName1 + " - " + car.UiD; //player's train is always named train 0.
                    else
                        car.CarID = "0 - " + car.UiD; //player's train is always named train 0.
                    if (car is EndOfTrainDevice endOfTrain)
                        train.EndOfTrainDevice = endOfTrain;
                    car.FreightAnimations?.Load(wagon.LoadDataList);

                    train.Length += car.CarLengthM;

                    if (ActivityModel != null && car is MSTSDieselLocomotive mstsDieselLocomotive)
                        mstsDieselLocomotive.DieselLevelL = mstsDieselLocomotive.MaxDieselLevelL * ActivityModel.FuelLevels[FuelType.Diesel] / 100.0f;

                    if (ActivityModel != null && car is MSTSSteamLocomotive mstsSteamLocomotive)
                    {
                        mstsSteamLocomotive.CombinedTenderWaterVolumeUKG = (float)(Mass.Kilogram.ToLb(mstsSteamLocomotive.MaxLocoTenderWaterMassKG) / 10.0f) * ActivityModel.FuelLevels[FuelType.Water] / 100.0f;
                        mstsSteamLocomotive.TenderCoalMassKG = mstsSteamLocomotive.MaxTenderCoalMassKG * ActivityModel.FuelLevels[FuelType.Coal] / 100.0f;
                    }
                }
                catch (Exception error)
                {
                    // First wagon is the player's loco and required, so issue a fatal error message
                    if (wagon == conFile.Train.Wagons[0])
                        throw new FileLoadException(wagonFilePath, error);
                    Trace.WriteLine(new FileLoadException(wagonFilePath, error));
                }
            }// for each rail car

            train.CheckFreight();
            train.SetDistributedPowerUnitIds();

            train.PresetExplorerPath(aiPath);
            train.ControlMode = TrainControlMode.Explorer;

            TrackCircuitPartialPathRoute tempRoute = train.CalculateInitialTrainPosition();
            if (tempRoute.Count == 0)
            {
                throw new InvalidDataException("Player train original position not clear");
            }

            train.SetInitialTrainRoute(tempRoute);
            train.CalculatePositionOfCars();
            train.ResetInitialTrainRoute(tempRoute);

            train.CalculatePositionOfCars();
            Trains.Add(train);

            // Note the initial position to be stored by a Save and used in Menu.exe to calculate DistanceFromStartM 
            InitialLocation = Trains[0].FrontLocation;

            PlayerLocomotive = InitialPlayerLocomotive();
            train.TrainMaxSpeedMpS = (conFile.Train.MaxVelocity == null) ||
                ((conFile.Train.MaxVelocity.A <= 0f) || (conFile.Train.MaxVelocity.A == 40f))
                ? Math.Min(RouteModel.SpeedRestrictions[SpeedRestrictionType.Route], (PlayerLocomotive).MaxSpeedMpS)
                : Math.Min(RouteModel.SpeedRestrictions[SpeedRestrictionType.Route], conFile.Train.MaxVelocity.A);

            double prevEQres = train.BrakeSystem.EqualReservoirPressurePSIorInHg;
            train.AITrainBrakePercent = 100; //<CSComment> This seems a tricky way for the brake modules to test if it is an AI train or not
            train.BrakeSystem.EqualReservoirPressurePSIorInHg = prevEQres; // The previous command modifies EQ reservoir pressure, causing issues with EP brake systems, so restore to prev value

            //            if ((PlayerLocomotive as MSTSLocomotive).EOTEnabled != MSTSLocomotive.EOTenabled.no)
            //                train.EOT = new EOT((PlayerLocomotive as MSTSLocomotive).EOTEnabled, false, train);

            return (train);
        }

        // used for activity and activity in explore mode; creates the train within the AITrain class
        private AITrain InitializeAPPlayerTrain()
        {
            string playerServiceFileName;
            ServiceFile srvFile;
            if (ActivityFile?.Activity?.Serial != -1)
            {
                playerServiceFileName = ActivityFile.Activity.PlayerServices.Name;
                srvFile = new ServiceFile(RouteFolder.ServiceFile(playerServiceFileName));
            }
            else
            {
                playerServiceFileName = Path.GetFileNameWithoutExtension(exploreConsist);
                srvFile = new ServiceFile(playerServiceFileName, playerServiceFileName, PlayerPath);
            }
            ConsistFileName = RouteFolder.ContentFolder.ConsistFile(srvFile.TrainConfig);
            PlayerTraffics player_Traffic_Definition = ActivityFile.Activity.PlayerServices.PlayerTraffics;
            ServiceTraffics aPPlayer_Traffic_Definition = new ServiceTraffics(playerServiceFileName, player_Traffic_Definition);
            Services aPPlayer_Service_Definition = new Services(playerServiceFileName, player_Traffic_Definition);

            PlayerPath ??= Task.Run(async () => await RouteModel.PathModel(srvFile.PathId.Trim(), CancellationToken.None).ConfigureAwait(false)).Result;

            AITrain train = new AI(this).CreateAITrainDetail(aPPlayer_Service_Definition, aPPlayer_Traffic_Definition, srvFile, TimetableMode, true);
            train.Name = "PLAYER";
            train.Cars[0].Headlight = HeadLightState.HeadlightOff;
            OriginalPlayerTrain = train;
            train.Efficiency = 0.9f; // Forced efficiency, as considered most similar to human player
            TrackCircuitPartialPathRoute tempRoute = train.CalculateInitialTrainPosition();
            if (tempRoute.Count == 0)
            {
                throw new InvalidDataException("Player train original position not clear");
            }
            train.SetInitialTrainRoute(tempRoute);
            train.CalculatePositionOfCars();
            train.ResetInitialTrainRoute(tempRoute);

            train.CalculatePositionOfCars();
            train.TrainType = TrainType.AiPlayerDriven;
            Trains.Add(train);

            // Note the initial position to be stored by a Save and used in Menu.exe to calculate DistanceFromStartM 
            InitialLocation = Trains[0].FrontLocation;

            PlayerLocomotive = InitialPlayerLocomotive();
            if (train.MaxVelocityA <= 0f || train.MaxVelocityA == 40f)
                train.TrainMaxSpeedMpS = Math.Min(RouteModel.SpeedRestrictions[SpeedRestrictionType.Route], (PlayerLocomotive).MaxSpeedMpS);
            else
                train.TrainMaxSpeedMpS = Math.Min(RouteModel.SpeedRestrictions[SpeedRestrictionType.Route], train.MaxVelocityA);
            if (train.InitialSpeed > 0 && train.MovementState != AiMovementState.StationStop)
            {
                train.InitializeMoving();
                train.MovementState = AiMovementState.Braking;
            }
            else if (train.InitialSpeed == 0)
                train.InitializeBrakes();

            // process player passing paths as required
            if (SignalEnvironment.UseLocationPassingPaths)
            {
                TrackDirection orgDirection = train.RearTrackTraveller.Direction.Reverse();
                _ = new TrackCircuitRoutePath(train.Path, orgDirection, 0, -1);
            }

            train.IsTilting = ConsistFileName.Contains("tilted", StringComparison.OrdinalIgnoreCase);

            //            if ((PlayerLocomotive as MSTSLocomotive).EOTEnabled != MSTSLocomotive.EOTenabled.no)
            //                train.EOT = new EOT((PlayerLocomotive as MSTSLocomotive).EOTEnabled, false, train);

            return train;
        }

        /// <summary>
        /// Set up trains based on info in the static consists listed in the activity file.
        /// </summary>
        private void InitializeStaticConsists()
        {
            if (ActivityFile?.Activity?.ActivityObjects == null)
                return;
            // for each static consist
            foreach (ActivityObject activityObject in ActivityFile.Activity.ActivityObjects)
            {
                try
                {
                    // construct train data
                    Train train = new Train
                    {
                        TrainType = TrainType.Static,
                        Name = "STATIC" + "-" + activityObject.ID
                    };
                    TrackDirection consistDirection = activityObject.Direction switch // TODO, we don't really understand this
                    {
                        0 => TrackDirection.Reverse,    // reversed ( confirmed on L&PS route )
                        18 => TrackDirection.Ahead,     // forward ( confirmed on ON route )
                        131 => TrackDirection.Ahead,    // forward ( confirmed on L&PS route )
                        _ => TrackDirection.Ahead,      // forward ( confirmed on L&PS route )
                    };
                    // FIXME: Where are TSectionDat and TDB from?
                    TrackTraveller rearTraveller = TrackTraveller.InitializeTraveller(activityObject.Location, consistDirection)
                        ?? throw new InvalidDataException($"{activityObject.Location} could not be found in the track database.");
                    train.RearTrackTraveller = rearTraveller;
                    // add wagons in reverse order - ie first wagon is at back of train
                    // static consists are listed back to front in the activities, so we have to reverse the order, and flip the cars
                    // when we add them to ORTS
                    for (int iWagon = activityObject.TrainSet.Wagons.Count - 1; iWagon >= 0; --iWagon)
                    {
                        Wagon wagon = activityObject.TrainSet.Wagons[iWagon];
                        string wagonFilePath = RouteFolder.ContentFolder.WagonFile(wagon.Folder, wagon.Name);
                        if (wagon.IsEngine)
                            wagonFilePath = Path.ChangeExtension(wagonFilePath, ".eng");
                        else if (wagon.IsEOT)
                        {
                            string wagonFolder = Path.Combine(RouteFolder.ContentFolder.Folder, "trains\\orts_eot", wagon.Folder);
                            wagonFilePath = wagonFolder + @"\" + wagon.Name + ".eot";
                        }

                        if (!File.Exists(wagonFilePath))
                        {
                            Trace.TraceWarning($"Ignored missing {(wagon.IsEngine ? "engine" : "wagon")} {wagonFilePath} in activity definition {activityObject.TrainSet.Name}");
                            continue;
                        }

                        try // Load could fail if file has bad data.
                        {
                            TrainCar car = RollingStock.Load(train, wagonFilePath);
                            car.Flipped = !wagon.Flip;
                            car.UiD = wagon.UiD;
                            car.CarID = activityObject.ID + " - " + car.UiD;
                            if (car is EndOfTrainDevice endOfTrain)
                                train.EndOfTrainDevice = endOfTrain;
                            car.FreightAnimations?.Load(wagon.LoadDataList);
                        }
                        catch (Exception error)
                        {
                            Trace.WriteLine(new FileLoadException(wagonFilePath, error));
                        }
                    }// for each rail car

                    if (train.Cars.Count == 0)
                        return;

                    // in static consists, the specified location represents the middle of the last car, 
                    // our TDB traveller is always at the back of the last car so it needs to be repositioned
                    TrainCar lastCar = train.LastCar;
                    train.RearTrackTraveller = train.RearTrackTraveller.Move(-lastCar.CarLengthM / 2f);

                    train.CalculatePositionOfCars();
                    train.InitializeBrakes();
                    train.CheckFreight();
                    train.ReverseFormation(false); // When using autopilot mode this is needed for correct working of train switching
                    train.SetDistributedPowerUnitIds();
                    bool validPosition = train.PostInit();
                    if (validPosition)
                        Trains.Add(train);
                }
                catch (Exception error)
                {
                    Trace.WriteLine(error);
                }
            }// for each train
        }

        private async Task<ImmutableArray<TrainSaveState>> SaveTrains()
        {
            if (PlayerLocomotive.Train != Trains[0])
            {
                for (int i = 1; i < Trains.Count; i++)
                {
                    if (PlayerLocomotive.Train == Trains[i])
                    {
                        Trains[i] = Trains[0];
                        Trains[0] = PlayerLocomotive.Train;
                        break;
                    }
                }
            }

            // do not save AI trains (done by AITrain)
            // do not save Timetable Trains (done by TTTrain through AITrain)
            return await Trains.Where((train) => train.TrainType != TrainType.Ai && train.TrainType != TrainType.AiIncorporated) // && train is not TTTrain)
                .SnapshotImmutableArray<TrainSaveState, Train>().ConfigureAwait(false);
        }

        Train ISaveStateRestoreApi<TrainSaveState, Train>.CreateRuntimeTarget(TrainSaveState saveState)
        {
            return saveState.TimetableTrainSaveState != null ? new TTTrain() : saveState.AiTrainSaveState != null ? new AITrain() : new Train();
        }

        AITrain ISaveStateRestoreApi<TrainSaveState, AITrain>.CreateRuntimeTarget(TrainSaveState saveState)
        {
            return saveState.TimetableTrainSaveState != null ? new TTTrain() : saveState.AiTrainSaveState != null ? new AITrain() : throw new InvalidCastException("Invalid Train Type");
        }

        /// <summary>
        ///  Get Autogenerated train by number
        /// </summary>
        /// <param name="reqNumber"></param>
        /// <returns></returns>
        public TTTrain GetAutoGenTTTrainByNumber(int reqNumber)
        {
            TTTrain returnTrain = null;
            if (AutoGenDictionary.TryGetValue(reqNumber, out AITrain aITrain))
            {
                returnTrain = aITrain as TTTrain;
                returnTrain.AI.AutoGenTrains.Remove(aITrain);
                AutoGenDictionary.Remove(reqNumber);
                returnTrain.RoutedBackward = new Train.TrainRouted(returnTrain, Direction.Backward);
                returnTrain.RoutedForward = new Train.TrainRouted(returnTrain, Direction.Forward);
            }
            return (returnTrain);
        }

        public void UncoupleBehind(int carPosition)
        {
            // check on car position in case of mouse jitter
            if (carPosition <= PlayerLocomotive.Train.Cars.Count - 1)
                UncoupleBehind(PlayerLocomotive.Train.Cars[carPosition], true);
        }

        public void UncoupleBehind(TrainCar car, bool keepFront) =>
            TryUncoupleBehind(car, keepFront, static () => (true, null));

        internal bool DetachedTrainNumberAvailable(int number) => UncoupleInput.IsValidDetachedTrainNumber(number)
            && !TrainDictionary.ContainsKey(number) && !Trains.Exists(train => train.Number == number);

        internal bool TryUncoupleBehind(TrainCar car, bool keepFront, Func<(bool Apply, int? JournalTrainNumber)> beforeSplit)
        {
            Train train = car.Train;

            if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.TrainOK2Decouple(Confirmer, train))
                return false;
            int i = train.Cars.IndexOf(car);
            if (i < 0 || i == train.Cars.Count - 1)
                return false;
            (bool apply, int? journalTrainNumber) = beforeSplit();
            i = train.Cars.IndexOf(car);
            if (!apply || i < 0 || i == train.Cars.Count - 1)
                return false;
            if (journalTrainNumber.HasValue)
            {
                if (train.IncorporatedTrainNo != -1 || !DetachedTrainNumberAvailable(journalTrainNumber.Value))
                    return false;
            }
            else
            {
                Log?.InvalidatePeriodicCommandJournal(CommandJournalStopReason.UnsupportedCommand, nameof(TryUncoupleBehind));
            }
            ++i;

//            TrainCar lead = train.LeadLocomotive;
            Train train2;
            if (train.IncorporatedTrainNo == -1)
            {
                train2 = new Train(train, journalTrainNumber);
                Trains.Add(train2);
            }
            else
            {
                train2 = TrainDictionary[train.IncorporatedTrainNo];
            }

            if (MultiPlayerManager.IsMultiPlayer() && !(train2 is AITrain))
                train2.ControlMode = TrainControlMode.Explorer;
            // Player locomotive is in first or in second part of train?
            int j = 0;
            while (train.Cars[j] != PlayerLocomotive && j < i)
                j++;

            // This is necessary, because else we had to create an AI train and not a train when in autopilot mode
            if ((train.IsActualPlayerTrain && j >= i) || !keepFront)
            {
                // Player locomotive in second part of train, move first part of cars to the new train
                for (int k = 0; k < i; ++k)
                {
                    TrainCar newcar = train.Cars[k];
                    train2.Cars.Add(newcar);
                    newcar.Train = train2;
                }

                // and drop them from the old train
                for (int k = i - 1; k >= 0; --k)
                {
                    train.Cars.RemoveAt(k);
                }

                train.FirstCar.CouplerSlackM = 0;
                if (train.LeadLocomotiveIndex >= 0)
                    train.LeadLocomotiveIndex -= i;
            }
            else
            {
                // move rest of cars to the new train

                for (int k = i; k < train.Cars.Count; ++k)
                {
                    TrainCar newcar = train.Cars[k];
                    train2.Cars.Add(newcar);
                    newcar.Train = train2;
                }

                // and drop them from the old train
                for (int k = train.Cars.Count - 1; k >= i; --k)
                {
                    train.Cars.RemoveAt(k);
                }

                train.LastCar.CouplerSlackM = 0;

            }

            // and fix up the travellers
            if (train.IsActualPlayerTrain && j >= i || !keepFront)
            {
                train2.FrontTrackTraveller = train.FrontTrackTraveller;
                train.CalculatePositionOfCars();
                train2.RearTrackTraveller = train.FrontTrackTraveller;
                train2.CalculatePositionOfCars();  // fix the front traveller
                train.DistanceTravelledM -= train2.Length;
            }
            else
            {
                train2.RearTrackTraveller = train.RearTrackTraveller;
                train2.CalculatePositionOfCars();  // fix the front traveller
                train.RepositionRearTraveller();    // fix the rear traveller
            }

            train.ActivityClearingDistanceM = train.Cars.Count < Train.StandardTrainMinCarNo ? Train.ShortClearingDistanceM : Train.StandardClearingDistanceM;
            train2.ActivityClearingDistanceM = train2.Cars.Count < Train.StandardTrainMinCarNo ? Train.ShortClearingDistanceM : Train.StandardClearingDistanceM;


            train.UncoupledFrom = train2;
            train2.UncoupledFrom = train;
            train2.SpeedMpS = train.SpeedMpS;
            train2.Cars[0].BrakeSystem.FrontBrakeHoseConnected = false;
            train2.AITrainDirectionForward = train.AITrainDirectionForward;

            // It is an action, not just a simple copy, thus don't do it if the train is driven by the player:
            if (PlayerLocomotive == null)
                train2.AITrainBrakePercent = train.AITrainBrakePercent;

            if (train.IncorporatedTrainNo != -1)
            {
                train2.AITrainBrakePercent = 100;
                train2.TrainType = TrainType.Ai;
                train.IncorporatedTrainNo = -1;
                train2.MUDirection = MidpointDirection.Forward;
            }
            else
                train2.TrainType = TrainType.Static;
            train2.LeadLocomotive = null;
            if ((train.TrainType == TrainType.Ai || train.TrainType == TrainType.AiPlayerHosting) && train2.TrainType == TrainType.Static)
                train2.InitializeBrakes();
            else
            {
                train2.Cars[0].BrakeSystem.PropagateBrakePressure(5);
                foreach (MSTSWagon wagon in train2.Cars)
                    wagon.MSTSBrakeSystem.Update(5);
            }
            bool inPath;

            if ((train.IsActualPlayerTrain && j >= i) || !keepFront)
            {
                train.TemporarilyRemoveFromTrack();
                inPath = train2.UpdateTrackActionsUncoupling(false);
                train.UpdateTrackActionsUncoupling(false);
            }
            else
            {
                train.UpdateTrackActionsUncoupling(true);
                inPath = train2.UpdateTrackActionsUncoupling(false);
            }
            if (!inPath && train2.TrainType == TrainType.Ai)
            // Out of path, degrade to static
            {
                train2.TrainType = TrainType.Static;
                ((AITrain)train2).AI.TrainsToRemoveFromAI.Add((AITrain)train2);
            }
            if (train2.TrainType == TrainType.Ai)
            {
                // Move reversal point under train if there is one in the section where the train is
                if (train2.PresentPosition[Direction.Forward].TrackCircuitSectionIndex ==
                                    train2.TCRoute.TCRouteSubpaths[train2.TCRoute.ActiveSubPath][^1].TrackCircuitSection.Index &&
                    train2.TCRoute.ActiveSubPath < train2.TCRoute.TCRouteSubpaths.Count - 1)
                {
                    train2.TCRoute.ReversalInfo[train2.TCRoute.ActiveSubPath].ReverseReversalOffset = train2.PresentPosition[Direction.Forward].Offset - 10f;
                    train2.AuxActionsContainer.MoveAuxActionAfterReversal(train2);
                }
                else if ((train.IsActualPlayerTrain && j >= i) || !keepFront)
                {
                    train2.AuxActionsContainer.MoveAuxAction(train2);
                }
                ((AITrain)train2).ResetActions(true);
            }
            if (MultiPlayerManager.IsMultiPlayer())
            {
                if (!(train is AITrain))
                    train.ControlMode = TrainControlMode.Explorer;
                if (!(train2 is AITrain))
                    train2.ControlMode = TrainControlMode.Explorer;
            }

            if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.IsServer())
            {
                //add the new train to a list of uncoupled trains, handled specially
                if (PlayerLocomotive != null && PlayerLocomotive.Train == train)
                    MultiPlayerManager.Instance().AddUncoupledTrains(train2);
            }


            train.CheckFreight();
            train.SetDistributedPowerUnitIds();
            train.ReinitializeEOT();
            train2.CheckFreight();
            train2.SetDistributedPowerUnitIds();
            train2.ReinitializeEOT();

            train.Update(0);   // stop the wheels from moving etc
            train2.Update(0);  // stop the wheels from moving etc

            car.SignalEvent(TrainEvent.Uncouple);
            // TODO which event should we fire
            //car.CreateEvent(62);  these are listed as alternate events
            //car.CreateEvent(63);
            if (MultiPlayerManager.IsMultiPlayer())
            {
                MultiPlayerManager.Broadcast(new TrainUncoupleMessage(train, train2));
            }
            if (Confirmer != null && IsReplaying)
                Confirmer.Confirm(CabControl.Uncouple, train.LastCar.CarID);
            AI?.TrainListChanged = true;
            if (train2.TrainType == TrainType.Static && (train.TrainType == TrainType.Player || train.TrainType == TrainType.AiPlayerDriven))
            {
                // check if detached on turntable or transfertable
                ActiveMovingTable?.CheckTrainOnMovingTable(train2);
            }
            return true;
        }

        /// <summary>
        /// Performs first part of player train switch
        /// </summary>
        private void StartSwitchPlayerTrain()
        {
            if (TrainSwitcher.SelectedAsPlayer != null && !TrainSwitcher.SelectedAsPlayer.IsActualPlayerTrain)
            {
                Log?.InvalidatePeriodicCommandJournal(CommandJournalStopReason.TargetChanged);
                Train selectedAsPlayer = TrainSwitcher.SelectedAsPlayer;
                if (PlayerLocomotive.Train is AITrain aiPlayerTrain && !PlayerLocomotive.Train.IsPathless)
                {
                    if (aiPlayerTrain.ControlMode == TrainControlMode.Manual)
                        TrainSwitcher.SuspendOldPlayer = true; // force suspend state to avoid disappearing of train;
                    if (TrainSwitcher.SuspendOldPlayer &&
                        (aiPlayerTrain.SpeedMpS < -0.025 || aiPlayerTrain.SpeedMpS > 0.025 || aiPlayerTrain.IsMoving()))
                    {
                        Confirmer.Message(ConfirmLevel.Warning, Catalog.GetString("Train can't be suspended with speed not equal 0"));
                        TrainSwitcher.SuspendOldPlayer = false;
                        TrainSwitcher.ClickedSelectedAsPlayer = false;
                        return;
                    }
                    if (aiPlayerTrain.TrainType == TrainType.AiPlayerDriven)
                    {
                        // it must be autopiloted first
                        aiPlayerTrain.SwitchToAutopilotControl();
                    }
                    // and now switch!
                    aiPlayerTrain.TrainType = TrainType.Ai;
                    AI.AITrains.Add(aiPlayerTrain);
                    if (TrainSwitcher.SuspendOldPlayer)
                    {
                        aiPlayerTrain.MovementState = AiMovementState.Suspended;
                        if (aiPlayerTrain.ValidRoutes[Direction.Forward] != null && aiPlayerTrain.PresentPosition[Direction.Forward].RouteListIndex != -1 &&
                            aiPlayerTrain.ValidRoutes[Direction.Forward].Count > aiPlayerTrain.PresentPosition[Direction.Forward].RouteListIndex + 1)
                            SignalEnvironment.BreakDownRoute(aiPlayerTrain.ValidRoutes[Direction.Forward][aiPlayerTrain.PresentPosition[Direction.Forward].RouteListIndex + 1].TrackCircuitSection.Index,
                               aiPlayerTrain.RoutedForward);
                        TrainSwitcher.SuspendOldPlayer = false;
                    }
                }
                else if (selectedAsPlayer.TrainType == TrainType.AiIncorporated && selectedAsPlayer.IncorporatingTrain.IsPathless)
                {
                    // the former static train disappears now and becomes part of the other train. TODO; also wagons must be moved.
                    Train dyingTrain = PlayerLocomotive.Train;

                    // move all cars to former incorporated train
                    for (int k = 0; k < dyingTrain.Cars.Count; ++k)
                    {
                        TrainCar newcar = dyingTrain.Cars[k];
                        selectedAsPlayer.Cars.Add(newcar);
                        newcar.Train = selectedAsPlayer;
                    }

                    // and drop them from the old train
                    for (int k = dyingTrain.Cars.Count - 1; k >= 0; --k)
                    {
                        dyingTrain.Cars.RemoveAt(k);
                    }

                    // and fix up the travellers
                    selectedAsPlayer.RearTrackTraveller = dyingTrain.RearTrackTraveller;
                    selectedAsPlayer.FrontTrackTraveller = dyingTrain.FrontTrackTraveller;
                    // are following lines needed?
                    //                       selectedAsPlayer.CalculatePositionOfCars(0);  // fix the front traveller
                    //                       selectedAsPlayer.RepositionRearTraveller();    // fix the rear traveller

                    selectedAsPlayer.ActivityClearingDistanceM = dyingTrain.ActivityClearingDistanceM;

                    selectedAsPlayer.SpeedMpS = dyingTrain.SpeedMpS;
                    selectedAsPlayer.AITrainDirectionForward = dyingTrain.AITrainDirectionForward;

                    selectedAsPlayer.AITrainBrakePercent = 100;
                    selectedAsPlayer.TrainType = TrainType.Ai;
                    selectedAsPlayer.MUDirection = MidpointDirection.Forward;

                    selectedAsPlayer.LeadLocomotive = null;
                    selectedAsPlayer.Cars[0].BrakeSystem.PropagateBrakePressure(5);
                    foreach (MSTSWagon wagon in selectedAsPlayer.Cars)
                        wagon.MSTSBrakeSystem.Update(5);

                    // and now let the former static train die
                    dyingTrain.RemoveFromTrack();
                    dyingTrain.TrainDeadlockInfo.ClearDeadlocks();
                    Trains.Remove(dyingTrain);
                    TrainDictionary.Remove(dyingTrain.Number);
                    NameDictionary.Remove(dyingTrain.Name);

                    bool inPath = selectedAsPlayer.UpdateTrackActionsUncoupling(false);

                    if (!inPath && selectedAsPlayer.TrainType == TrainType.Ai)
                    // Out of path, degrade to static
                    {
                        selectedAsPlayer.TrainType = TrainType.Static;
                        ((AITrain)selectedAsPlayer).AI.TrainsToRemoveFromAI.Add((AITrain)selectedAsPlayer);
                    }
                    if (selectedAsPlayer.TrainType == TrainType.Ai)
                    {
                        ((AITrain)selectedAsPlayer).AI.TrainListChanged = true;
                        // Move reversal point under train if there is one in the section where the train is
                        if (selectedAsPlayer.PresentPosition[Direction.Forward].TrackCircuitSectionIndex ==
                                            selectedAsPlayer.TCRoute.TCRouteSubpaths[selectedAsPlayer.TCRoute.ActiveSubPath][^1].TrackCircuitSection.Index &&
                            selectedAsPlayer.TCRoute.ActiveSubPath < selectedAsPlayer.TCRoute.TCRouteSubpaths.Count - 1)
                        {
                            selectedAsPlayer.TCRoute.ReversalInfo[selectedAsPlayer.TCRoute.ActiveSubPath].ReverseReversalOffset = selectedAsPlayer.PresentPosition[Direction.Forward].Offset - 10f;
                            selectedAsPlayer.AuxActionsContainer.MoveAuxActionAfterReversal(selectedAsPlayer);
                        }
                        ((AITrain)selectedAsPlayer).ResetActions(true);
                    }
                    if (MultiPlayerManager.IsMultiPlayer() && !MultiPlayerManager.IsServer())
                    {
                        selectedAsPlayer.ControlMode = TrainControlMode.Explorer;
                        //add the new train to a list of uncoupled trains, handled specially
                        if (PlayerLocomotive != null)
                            MultiPlayerManager.Instance().AddUncoupledTrains(selectedAsPlayer);
                    }


                    selectedAsPlayer.CheckFreight();
                    selectedAsPlayer.SetDistributedPowerUnitIds(true);

                    selectedAsPlayer.Update(0);  // stop the wheels from moving etc
                    TrainSwitcher.PickedTrainFromList = selectedAsPlayer;
                    TrainSwitcher.ClickedTrainFromList = true;


                }
                else
                {
                    // this was a static train before
                    Train playerTrain = PlayerLocomotive.Train;
                    if (playerTrain != null)
                    {
                        if (playerTrain.SpeedMpS < -0.1 || playerTrain.SpeedMpS > 0.1)
                        {
                            Confirmer.Message(ConfirmLevel.Warning, Catalog.GetString("To return to static train speed must be = 0"));
                            TrainSwitcher.SuspendOldPlayer = false;
                            TrainSwitcher.ClickedSelectedAsPlayer = false;
                            return;
                        }
                        if (playerTrain.ValidRoutes[Direction.Forward] != null && playerTrain.ValidRoutes[Direction.Forward].Count > playerTrain.PresentPosition[Direction.Forward].RouteListIndex + 1)
                            SignalEnvironment.BreakDownRoute(playerTrain.ValidRoutes[Direction.Forward][playerTrain.PresentPosition[Direction.Forward].RouteListIndex + 1].TrackCircuitSection.Index,
                            playerTrain.RoutedForward);
                        if (playerTrain.ValidRoutes[Direction.Backward] != null && playerTrain.ValidRoutes[Direction.Backward].Count > playerTrain.PresentPosition[Direction.Backward].RouteListIndex + 1)
                            SignalEnvironment.BreakDownRoute(playerTrain.ValidRoutes[Direction.Backward][playerTrain.PresentPosition[Direction.Backward].RouteListIndex + 1].TrackCircuitSection.Index,
                            playerTrain.RoutedBackward);
                        playerTrain.ControlMode = TrainControlMode.Undefined;
                        playerTrain.TrainType = TrainType.Static;
                        playerTrain.SpeedMpS = 0;
                        foreach (TrainCar car in playerTrain.Cars)
                            car.SpeedMpS = 0;
                        playerTrain.CheckFreight();
                        playerTrain.SetDistributedPowerUnitIds();
                        playerTrain.InitializeBrakes();
                    }
                }
                Train oldPlayerTrain = PlayerLocomotive.Train;
                if (selectedAsPlayer.TrainType != TrainType.Static)
                {
                    AITrain playerTrain = selectedAsPlayer as AITrain;
                    if (!(playerTrain.TrainType == TrainType.AiIncorporated && playerTrain.IncorporatingTrain == PlayerLocomotive.Train))
                    {
                        PlayerLocomotive = SetPlayerLocomotive(playerTrain);
                        if (oldPlayerTrain != null)
                            oldPlayerTrain.LeadLocomotiveIndex = -1;
                    }
                }
                else
                {
                    Train pathlessPlayerTrain = selectedAsPlayer;
                    pathlessPlayerTrain.IsPathless = true;
                    PlayerLocomotive = SetPlayerLocomotive(pathlessPlayerTrain);
                    oldPlayerTrain?.LeadLocomotiveIndex = -1;
                }
                // This transfer is not in the replay history; subsequent inputs may target a different train.
                Log?.DiscardManualReplayHistory();
                playerSwitchOngoing = true;
                if (MultiPlayerManager.IsMultiPlayer())
                {
                    MultiPlayerManager.Broadcast(new PlayerTrainChangeMessage(PlayerLocomotive.Train));
                }
            }
            else
            {
                TrainSwitcher.ClickedSelectedAsPlayer = false;
                AI.TrainListChanged = true;
            }
        }

        private void CompleteSwitchPlayerTrain()
        {
            if (PlayerLocomotive.Train.TrainType != TrainType.Static)
            {
                AI.AITrains.Remove(PlayerLocomotive.Train as AITrain);
                if ((PlayerLocomotive.Train as AITrain).MovementState == AiMovementState.Suspended)
                {
                    PlayerLocomotive.Train.Reinitialize();
                    (PlayerLocomotive.Train as AITrain).MovementState = Math.Abs(PlayerLocomotive.Train.SpeedMpS) <= MaxStoppedMpS ?
                        AiMovementState.Init : AiMovementState.Braking;
                }
                (PlayerLocomotive.Train as AITrain).SwitchToPlayerControl();
            }
            else
            {
                PlayerLocomotive.Train.CreatePathlessPlayerTrain();
            }
            OnPlayerLocomotiveChanged();
            playerSwitchOngoing = false;
            TrainSwitcher.ClickedSelectedAsPlayer = false;
            AI.TrainListChanged = true;
        }

        /// <summary>
        /// Finds train to restart
        /// </summary>
        internal void RestartWaitingTrain(RestartWaitingTrain restartWaitingTrain)
        {
            AITrain trainToRestart = null;
            foreach (Train train in TrainDictionary.Values)
            {
                if (train is AITrain aiTrain && string.Equals(train.Name, restartWaitingTrain.WaitingTrainToRestart, StringComparison.OrdinalIgnoreCase))
                {
                    if (restartWaitingTrain.WaitingTrainStartingTime == -1 || (restartWaitingTrain.WaitingTrainStartingTime == aiTrain.StartTime))
                    {
                        trainToRestart = aiTrain;
                        trainToRestart.RestartWaitingTrain(restartWaitingTrain);
                        return;
                    }
                }
            }
            if (trainToRestart == null)
                Trace.TraceWarning("Train {0} to restart not found", restartWaitingTrain.WaitingTrainToRestart);
        }

        /// <summary>
        /// Derive log-file name from route path and activity name
        /// </summary>
        public string DeriveLogFile(string appendix)
        {
            const int maxLogFiles = 2;
            StringBuilder logfile = new StringBuilder();

            logfile.Append(RouteModel.Name);

            logfile.Append(ActivityModel == null ? !string.IsNullOrEmpty(TimetableFileName) ? $"{TimetableFileName}_{PlayerLocomotive.Train.Name}" : "_explorer" : "_" + ActivityModel.Name);

            logfile.Append(appendix);

            string logfileName = Path.Combine(RuntimeInfo.UserDataFolder, Path.ChangeExtension(logfile.ToString(), "csv"));

            int logCount = 0;

            while (File.Exists(logfileName) && logCount < maxLogFiles)
            {
                logfileName = Path.Combine(RuntimeInfo.UserDataFolder, Path.ChangeExtension($"{logfile}{logCount:00}", "csv"));
                logCount++;
            }

            if (logCount >= maxLogFiles)
            {
                logfileName = string.Empty;
            }
            return logfileName;
        }

        // Prefix with the activity filename so that, when resuming from the Menu.exe, we can quickly find those Saves 
        // that are likely to match the previously chosen route and activity.
        // Append the current date and time, so that each file is unique.
        // This is the "sortable" date format, ISO 8601, but with "." in place of the ":" which are not valid in filenames.
        public string SavePointName()
        {
            return string.Concat(ActivityType switch
            {
                ActivityType.Explorer => RouteModel.SavePointName(ActivityType.Explorer),
                ActivityType.ExploreActivity => RouteModel.SavePointName(ActivityType.ExploreActivity),
                ActivityType.Activity => RouteModel.SavePointName(ActivityModel),
                ActivityType.TimeTable => RouteModel.SavePointName(TimetableModel),
                _ => throw new NotImplementedException(),
            },
            MultiPlayerManager.IsMultiPlayer() && MultiPlayerManager.IsServer() ? " $Multipl$" : string.Empty,
            $" {DateTime.Now:yyyy'-'MM'-'dd HH'.'mm'.'ss}");
        }

        internal void OnAllowedSpeedRaised(Train train)
        {
            AllowedSpeedRaised?.Invoke(train, EventArgs.Empty);
        }

        internal void OnPlayerLocomotiveChanged()
        {
            PlayerLocomotiveChanged?.Invoke(this, EventArgs.Empty);
        }

        internal void OnPlayerTrainChanged(Train oldTrain, Train newTrain)
        {
            PlayerTrainChanged?.Invoke(this, new PlayerTrainChangedEventArgs(oldTrain, newTrain));
        }

        internal void OnRequestTTDetachWindow()
        {
            EventHandler requestTTDetachWindow = RequestTTDetachWindow;
            requestTTDetachWindow(this, EventArgs.Empty);
        }

        private bool OnQueryCarViewerLoaded(TrainCar car)
        {
            QueryCarViewerLoadedEventArgs query = new QueryCarViewerLoadedEventArgs(car);
            QueryCarViewerLoaded?.Invoke(this, query);
            return query.Loaded;
        }

        // Override User settings with activity creator settings if present in INCLUDE file
        private void OverrideUserSettings(ProfileUserSettingsModel userSettings, ORActivity activitySettings)
        {
            if (activitySettings.IsActivityOverride)
            {
                Trace.Write("\n------------------------------------------------------------------------------------------------");
                Trace.Write("\nThe following Option settings have been temporarily set by this activity \r\n(no permanent changes have been made to your settings):");

                // General TAB 

                userSettings.RetainersOnAllCars = activitySettings.Options.RetainersOnAllCars == 1;
                Trace.Write($"\n{"Retainers on all cars",-40}={userSettings.RetainersOnAllCars,6}");

                userSettings.GraduatedRelease = activitySettings.Options.GraduatedBrakeRelease == 1;
                Trace.Write($"\n{"Graduated Brake Release",-40}={userSettings.GraduatedRelease,6}");

                userSettings.SpeedControl = activitySettings.Options.SoundSpeedControl == 1;
                Trace.Write($"\n{"Sound speed control",-40}={userSettings.SpeedControl,6}");

                // Simulation TAB
                userSettings.ForcedRedStationStops = activitySettings.Options.ForcedRedAtStationStops != 0;
                Trace.Write($"\n{"Forced Red at Station Stops",-40}={userSettings.ForcedRedStationStops,6}");

                userSettings.UseLocationPassingPaths = activitySettings.Options.UseLocationPassingPaths == 1;
                Trace.Write($"\n{"Location Based Passing Paths",-40}={userSettings.UseLocationPassingPaths,6}");

                AdvancedAdhesionEnabled = activitySettings.Options.UseAdvancedAdhesion == 1;
                Trace.Write($"\n{"Use Advanced Adhesion",-40}={AdvancedAdhesionEnabled,6}");

                userSettings.CouplersBreak = activitySettings.Options.BreakCouplers == 1;
                Trace.Write($"\n{"Break Couplers",-40}={userSettings.CouplersBreak,6}");

                userSettings.CurveDependentSpeedLimits = activitySettings.Options.CurveSpeedDependent == 1;
                Trace.Write($"\n{"Curve Speed Dependent",-40}={userSettings.CurveDependentSpeedLimits,6}");

                userSettings.SteamHotStart = activitySettings.Options.HotStart == 1;
                Trace.Write($"\n{"Hot Start",-40}={userSettings.SteamHotStart,6}");

                Trace.Write($"\n{"Simple Control/Physics",-40}={activitySettings.Options.SimpleControlPhysics == 1,6}");

                // Data Logger TAB
                Trace.Write($"\n{"Verbose Configuration Messages",-40}={activitySettings.Options.VerboseConfigurationMessages == 1,6}");

                // Experimental TAB
                if (activitySettings.Options.AdhesionFactor > 0)
                {
                    userSettings.AdhesionFactor = activitySettings.Options.AdhesionFactor;
                    userSettings.AdhesionFactor = MathHelper.Clamp(userSettings.AdhesionFactor, 10, 200);
                    Trace.Write($"\n{"Adhesion Factor Correction",-40}={userSettings.AdhesionFactor,6}");
                }

                if (activitySettings.Options.AdhesionFactorChange > 0)
                {
                    userSettings.AdhesionFactorChange = activitySettings.Options.AdhesionFactorChange;
                    userSettings.AdhesionFactorChange = MathHelper.Clamp(userSettings.AdhesionFactorChange, 0, 100);
                    Trace.Write($"\n{"Adhesion Factor Change",-40}={userSettings.AdhesionFactorChange,6}");
                }

                userSettings.WeatherDependentAdhesion = activitySettings.Options.AdhesionProportionalToWeather == 1;
                Trace.Write($"\n{"Adhesion Proportional to Weather",-40}={userSettings.WeatherDependentAdhesion,6}");

                if (activitySettings.Options.ActivityRandomization > 0)
                {
                    userSettings.ActivityRandomizationLevel = activitySettings.Options.ActivityRandomization;
                    userSettings.ActivityRandomizationLevel = MathHelper.Clamp(userSettings.ActivityRandomizationLevel, 0, 3);
                    Trace.Write($"\n{"Activity Randomization",-40}={userSettings.ActivityRandomizationLevel,6}");
                }

                if (activitySettings.Options.ActivityWeatherRandomization > 0)
                {
                    userSettings.WeatherRandomizationLevel = activitySettings.Options.ActivityWeatherRandomization;
                    userSettings.WeatherRandomizationLevel = MathHelper.Clamp(userSettings.WeatherRandomizationLevel, 0, 3);
                    Trace.Write($"\n{"Activity Weather Randomization",-40}={userSettings.WeatherRandomizationLevel,6}");
                }

                if (activitySettings.Options.SuperElevationLevel > 0)
                {
                    userSettings.SuperElevationLevel = activitySettings.Options.SuperElevationLevel;
                    userSettings.SuperElevationLevel = MathHelper.Clamp(userSettings.SuperElevationLevel, 0, 10);
                    Trace.Write($"\n{"Super elevation - level",-40}={userSettings.SuperElevationLevel}");
                }

                if (activitySettings.Options.SuperElevationGauge > 0)
                {
                    userSettings.TrackGauge = activitySettings.Options.SuperElevationGauge;
                    userSettings.TrackGauge = MathHelper.Clamp(userSettings.TrackGauge, 300, 2500);
                    Trace.Write($"\n{"Super elevation - gauge",-40}={userSettings.TrackGauge,6}");
                }

                Trace.Write("\n------------------------------------------------------------------------------------------------");
            }
        }

        public void InitializeAiPlayerHosting()
        {
            Trains[0].LeadLocomotive = null;
            Trains[0].LeadLocomotiveIndex = -1;
        }
    } // Simulator
}
