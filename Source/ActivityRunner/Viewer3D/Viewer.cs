// COPYRIGHT 2009, 2010, 2011, 2012, 2013, 2014, 2015, 2016, 2017 by the Open Rails project.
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

// This file is the responsibility of the 3D & Environment Team.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Api;
using FreeTrainSimulator.Common.Calc;
using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Common.Xna;
using FreeTrainSimulator.Graphics.Window;
using FreeTrainSimulator.Graphics.Xna;
using FreeTrainSimulator.Models.Imported.State;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using GetText;

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

using Orts.ActivityRunner.Processes;
using Orts.ActivityRunner.Viewer3D.Common;
using Orts.ActivityRunner.Viewer3D.Environment;
using Orts.ActivityRunner.Viewer3D.PopupWindows;
using Orts.ActivityRunner.Viewer3D.RollingStock;
using Orts.ActivityRunner.Viewer3D.RollingStock.CabView;
using Orts.ActivityRunner.Viewer3D.Shapes;
using Orts.ActivityRunner.Viewer3D.Sound;
using Orts.Formats.Msts.Files;
using Orts.Simulation;
using Orts.Simulation.Activities;
using Orts.Simulation.AIs;
using Orts.Simulation.Commanding;
using Orts.Simulation.Commanding.Journaling;
using Orts.Simulation.Commanding.Operations;
using Orts.Simulation.Commanding.Replay;
using Orts.Simulation.Multiplayer;
using Orts.Simulation.Physics;
using Orts.Simulation.RollingStocks;
using Orts.Simulation.World;

namespace Orts.ActivityRunner.Viewer3D
{
    public enum DetailInfoType
    {
        GraphicDetails,
        GameDetails,
        WeatherDetails,
        TrainDetails,
        ConsistDetails,
        LocomotiveDetails,
        LocomotiveForce,
        ForceDetails,
        LocomotiveBrake,
        BrakeDetails,
        PowerSupplyDetails,
        DistributedPowerDetails,
        DispatcherDetails,
    }


    public partial class Viewer : IDisposable, ISaveStateApi<ViewerSaveState>
    {
        private CommandJournalSession commandJournalSession;
        private bool commandJournalStartFailed;
        private bool recoverySegmentRequested;
        internal bool CanRequestRecoverySegment => Simulator.ActivityType is ActivityType.Explorer or ActivityType.ExploreActivity && commandJournalSession?.CanStartSuccessor == true;
        internal bool AwaitingCommandJournalTakeover { get; private set; }
        private bool journalWeatherWarningShown;
        private bool journalAdhesionWarningShown;

        private bool pauseWindow;

        public static ICatalog Catalog { get; private set; }
        public ProfileUserSettingsModel UserSettings { get; }

        public UserCommandController<UserCommand> UserCommandController { get; }

        public EnumArray<DetailInfoBase, DetailInfoType> DetailInfo { get; } = new EnumArray<DetailInfoBase, DetailInfoType>();

        // Multi-threaded processes
        internal LoaderProcess LoaderProcess { get; private set; }
        internal UpdaterProcess UpdaterProcess { get; private set; }
        internal RenderProcess RenderProcess { get; private set; }
        internal SoundProcess SoundProcess { get; private set; }
        public string ContentPath { get; private set; }
        public SharedTextureManager TextureManager { get; private set; }
        public SharedMaterialManager MaterialManager { get; private set; }
        public SharedShapeManager ShapeManager { get; private set; }
        public SignalTypeDataManager SignalTypeDataManager { get; private set; }
        public Point DisplaySize { get { return RenderProcess.DisplaySize; } }
        // Components
        public GameHost Game { get; private set; }
        public Simulator Simulator { get; private set; }
        public World World { get; private set; }
        private SoundSource ViewerSounds { get; set; }
        /// <summary>
        /// Monotonically increasing time value (in seconds) for the game/viewer. Starts at 0 and only ever increases, at real-time.
        /// </summary>
        public double RealTime { get; private set; }

        private volatile Thread dispatcherThread;
        private Dispatcher.DispatcherWindow dispatcherWindow;

#pragma warning disable CA2213 // Disposable fields should be disposed
        private WindowManager<ViewerWindowType> windowManager;
#pragma warning restore CA2213 // Disposable fields should be disposed

        private InfoDisplay dataDump;
        // Route Information
        public TileManager Tiles { get; private set; }
        public TileManager LoTiles { get; private set; }
        public EnvironmentFile ENVFile { get; private set; }
        public TrackTypesFile TrackTypes { get; private set; }
        public SpeedpostDatFile SpeedpostDatFile { get; }
        public bool MilepostUnitsMetric { get; private set; }
        // Cameras
        public Camera Camera { get; set; } // Current camera
        public Camera AbovegroundCamera { get; private set; } // Previous camera for when automatically switching to cab.
        public CabCamera CabCamera { get; private set; } // Camera 1
        public HeadOutCamera HeadOutForwardCamera { get; private set; } // Camera 1+Up
        public HeadOutCamera HeadOutBackCamera { get; private set; } // Camera 2+Down
        public TrackingCamera FrontCamera { get; private set; } // Camera 2
        public TrackingCamera BackCamera { get; private set; } // Camera 3
        public TracksideCamera TracksideCamera { get; private set; } // Camera 4
        public SpecialTracksideCamera SpecialTracksideCamera { get; private set; } // Camera 4 for special points (platforms and level crossings)
        public PassengerCamera PassengerCamera { get; private set; } // Camera 5
        public BrakemanCamera BrakemanCamera { get; private set; } // Camera 6
        public List<FreeRoamCamera> FreeRoamCameraList { get; } = new List<FreeRoamCamera>();
        public FreeRoamCamera FreeRoamCamera { get { return FreeRoamCameraList[0]; } } // Camera 8
        public CabCamera3D ThreeDimCabCamera { get; } //Camera 0

        private readonly List<Camera> WellKnownCameras; // Providing Camera save functionality by GeorgeS

        private TrainCarViewer playerLocomotiveViewer;

        private Camera currentCamera;
        private float fieldOfView;

        internal bool Letterbox2DCab;

        public TrainCarViewer PlayerLocomotiveViewer
        {
            get => playerLocomotiveViewer;
            private set
            {
                if (playerLocomotiveViewer?.Car is MSTSLocomotive previous && !ReferenceEquals(previous, value?.Car))
                {
                    if (previous.LocomotivePowerSupply != null)
                        Log.ReleaseLivePowerButtons(previous.LocomotivePowerSupply);
                    Log.ReleaseLiveCabButtons(previous);
                }
                playerLocomotiveViewer?.UnregisterUserCommandHandling();
                playerLocomotiveViewer = value;
                playerLocomotiveViewer?.RegisterUserCommandHandling();
            }
        }  // we are controlling this loco, or null if we aren't controlling any

        // This is the train we are controlling
        public MSTSLocomotive PlayerLocomotive { get { return Simulator.PlayerLocomotive; } set { Simulator.PlayerLocomotive = value; } }
        public Train PlayerTrain => PlayerLocomotive?.Train;

        // This is the train we are viewing
        public Train SelectedTrain { get; private set; }

        private void CameraActivate()
        {
            if (Camera == null || !Camera.IsAvailable) //passenger camera may jump to a train without passenger view
                FrontCamera.Activate();
            else
                Camera.Activate();
        }

        private bool forceMouseVisible;
        private double mouseVisibleTillRealTime;
        private Cursor actualCursor = Cursors.Default;
        public bool SaveScreenshot { get; set; }
        public bool SaveActivityThumbnail { get; private set; }
        public string SaveActivityFileStem { get; private set; }

        public bool SoundDebugFormEnabled { get; set; }

        public TRPFile TRP { get; set; } // Track profile file

        private enum VisibilityState
        {
            Visible,
            Hidden,
            ScreenshotPending,
        };

        private VisibilityState Visibility = VisibilityState.Visible;

        // MSTS cab views are images with aspect ratio 4:3.
        // OR can use cab views with other aspect ratios where these are available.
        // On screen with other aspect ratios (e.g. 16:9), three approaches are possible:
        //   1) stretch the width to fit the screen. This gives flattened controls, most noticeable with round dials.
        //   2) clip the image losing a slice off top and bottom.
        //   3) letterbox the image by drawing black bars in the unfilled spaces.
        // Setting.Cab2DStretch controls the amount of stretch and clip. 0 is entirely clipped and 100 is entirely stretched.
        // No difference is seen on screens with 4:3 aspect ratio.
        // This adjustment assumes that the cab view is 4:3. Where the cab view matches the aspect ratio of the screen, use an adjustment of 100.
        public int CabHeightPixels { get; private set; }
        public int CabWidthPixels { get; private set; }
        public int CabYOffsetPixels { get; set; } // Note: Always -ve. Without it, the cab view is fixed to the top of the screen. -ve values pull it up the screen.
        public int CabXOffsetPixels { get; set; }
        public int CabExceedsDisplay { get; private set; } // difference between cabview texture vertical resolution and display vertical resolution
        public int CabExceedsDisplayHorizontally { get; private set; } // difference between cabview texture horizontal resolution and display vertical resolution
        public int CabYLetterboxPixels { get; set; } // offset the cab when drawing it if it is smaller than the display; both coordinates should always be >= 0
        public int CabXLetterboxPixels { get; set; }
        public float CabTextureInverseRatio { get; private set; } = 0.75f; // default of inverse of cab texture ratio 

        public CommandLog Log { get { return Simulator.Log; } }
        public static bool ClockTimeBeforeNoon => Simulator.Instance.ClockTime % 86400 < 43200;

        // After dawn and before dusk, so definitely daytime
        public bool Daytime => (MaterialManager.sunDirection.Y > 0.05f && ClockTimeBeforeNoon) || (MaterialManager.sunDirection.Y > 0.15f && !ClockTimeBeforeNoon);

        // Before dawn and after dusk, so definitely nighttime
        public bool Nighttime => (MaterialManager.sunDirection.Y < -0.05f && !ClockTimeBeforeNoon) || (MaterialManager.sunDirection.Y < -0.15f && ClockTimeBeforeNoon);

        public bool NightTexturesNotLoaded { get; set; } // At least one night texture hasn't been loaded
        public bool DayTexturesNotLoaded { get; set; } // At least one day texture hasn't been loaded
        public long LoadMemoryThreshold { get; set; } // Above this threshold loader doesn't bulk load day or night textures
        public bool TryLoadingNightTextures { get; set; }
        public bool TryLoadingDayTextures { get; set; }

        private bool lockShadows;
        private bool logRenderFrame;
        private bool uncoupleWithMouseActive;

        private void BindReplayOperations()
        {
            Log.SetMovingTableReplayAnimator(World.Scenery.TryAnimateMovingTable);
            Log.SetReplayRefillPickupResolver(request => MSTSLocomotiveViewer.ResolveRefillPickup(World.Scenery.WorldFiles, request));
            Log.SetReplayRefillStartedNotifier(immediate => MSTSLocomotiveViewer.NotifyRefillStarted(Simulator, immediate));
            Log.SetCabChangedNotifier(PresentCabChange);
            Log.SetReplayUncoupledNotifier(PresentUncouple);
        }

        /// <summary>
        /// Announces replay after the owning session has loaded and begun its command stream.
        /// </summary>
        internal void InitReplay()
        {
            BindReplayOperations();
            replayHasTracksidePlacements = Log.ReplayHistory.Any(IsTracksidePlacement) || Simulator.PendingReplayEntries.Any(IsTracksidePlacement);
            Simulator.CameraPresentationRequested -= ApplyCameraPresentation;
            Simulator.CameraPresentationRequested += ApplyCameraPresentation;
            if (Log.ReplayActive)
            {
                double duration = Log.ReplayEndsAt - Simulator.ClockTime;
                Simulator.Confirmer.PlainTextMessage(ConfirmLevel.Message, $"Replay started: ending at {FormatStrings.FormatApproximateTime(Log.ReplayEndsAt)} after {FormatStrings.FormatTime(duration)}", 3.0);
            }

            static bool IsTracksidePlacement(IReplayEntry entry) => entry is ReplayEntry<CameraReplayRequest> camera
                && camera.Payload.Action == CameraReplayAction.TracksidePlacement;
        }

        /// <summary>
        /// Initializes a new instances of the <see cref="Viewer3D"/> class based on the specified <paramref name="simulator"/> and <paramref name="game"/>.
        /// </summary>
        /// <param name="simulator">The <see cref="Simulator"/> with which the viewer runs.</param>
        /// <param name="game">The <see cref="Game"/> with which the viewer runs.</param>
        public Viewer(Simulator simulator, GameHost game)
        {
            CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.AssemblyName, null, RuntimeInfo.LocalesFolder);
            Catalog = CatalogManager.Catalog;

            Simulator = simulator ?? throw new ArgumentNullException(nameof(simulator));
            Game = game ?? throw new ArgumentNullException(nameof(game));
            UserSettings = game.UserSettings;

            RenderProcess = game.RenderProcess;
            UpdaterProcess = game.UpdaterProcess;
            LoaderProcess = game.LoaderProcess;
            SoundProcess = game.SoundProcess;

            UserCommandController = new UserCommandController<UserCommand>();

            WellKnownCameras = new List<Camera>
            {
                (CabCamera = new CabCamera(this)),
                (FrontCamera = new TrackingCamera(this, true)),
                (BackCamera = new TrackingCamera(this, false)),
                (PassengerCamera = new PassengerCamera(this)),
                (BrakemanCamera = new BrakemanCamera(this)),
                (HeadOutForwardCamera = new HeadOutCamera(this, true)),
                (HeadOutBackCamera = new HeadOutCamera(this, false)),
                (TracksideCamera = new TracksideCamera(this)),
                (SpecialTracksideCamera = new SpecialTracksideCamera(this)),
                new FreeRoamCamera(this, FrontCamera), // Any existing camera will suffice to satisfy .Save() and .Restore()
                (ThreeDimCabCamera = new CabCamera3D(this))
            };

            ContentPath = RuntimeInfo.ContentFolder;
            Trace.Write(" ENV");
            ENVFile = new EnvironmentFile(Path.Combine(Simulator.RouteFolder.EnvironmentFolder, Simulator.RouteModel.EnvironmentConditions[Simulator.Season, Simulator.WeatherType]));

            Trace.Write(" TTYPE");
            TrackTypes = new TrackTypesFile(Path.Combine(Simulator.RouteFolder.CurrentFolder, "TTYPE.DAT"));

            Tiles = new TileManager(Simulator.RouteFolder.TilesFolder, false);
            LoTiles = new TileManager(Simulator.RouteFolder.TilesFolderLow, true);
            MilepostUnitsMetric = Simulator.RouteModel.MetricUnits;

            Simulator.AllowedSpeedRaised += (object sender, EventArgs e) =>
            {
                if (Simulator.Confirmer != null && sender is Train train)
                {
                    var message = Catalog.GetString("Allowed speed raised to {0}", FormatStrings.FormatSpeedDisplay(train.AllowedMaxSpeedMpS, MilepostUnitsMetric));
                    Simulator.Confirmer.Message(ConfirmLevel.Information, message);
                }
            };

            Simulator.PlayerLocomotiveChanged += PlayerLocomotiveChanged;
            Simulator.PlayerTrainChanged += PlayerTrainChanged;
            Simulator.RequestTTDetachWindow += RequestTimetableDetachWindow;

            if (Simulator.ActivityRun != null)
            {
                // The speedpost.dat file is needed only to derive the shape names for the temporary speed restriction zones,
                // so it is opened only in activity mode
                if (Simulator.ActivityFile.Activity.ActivityRestrictedSpeedZones != null)
                {
                    string speedpostDatFile = Path.Combine(Simulator.RouteFolder.CurrentFolder, "speedpost.dat");
                    if (File.Exists(speedpostDatFile))
                    {
                        Trace.Write(" SPEEDPOST");
                        SpeedpostDatFile = new SpeedpostDatFile(speedpostDatFile, Simulator.RouteFolder.ShapesFolder);
                    }
                }
            }

            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.GraphicDetails] = new GraphicInformation(this));
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.GameDetails] = new RouteInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.WeatherDetails] = new WeatherInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.TrainDetails] = new TrainInformation(Catalog as Catalog));
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.ConsistDetails] = new ConsistInformation(Catalog as Catalog));
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.DistributedPowerDetails] = new DistributedPowerInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.DispatcherDetails] = new DispatcherInformation(Catalog as Catalog));
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.LocomotiveDetails] = new LocomotiveInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.ForceDetails] = new ForceInformation(Catalog as Catalog));
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.LocomotiveForce] = new LocomotiveForceInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.LocomotiveBrake] = new LocomotiveBrakeInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.BrakeDetails] = new BrakeInformation());
            game.SystemProcess.Updateables.Add(DetailInfo[DetailInfoType.PowerSupplyDetails] = new PowerSupplyInformation());
        }

        private void ActivityRun_OnEventTriggered(object sender, ActivityEventArgs e)
        {
            if (Simulator.ActivityRun?.IsPendingEvent(e.TriggeredEvent) == true)
                (windowManager[ViewerWindowType.ActivityWindow] as PopupWindows.ActivityWindow).OpenFromEvent(e.TriggeredEvent);
        }

        private void SaveSettings()
        {
            /// Settings which should be persisted in the model, need to be configured also in <see cref="FreeTrainSimulator.Models.Shim.ProfileSettingsExtensions.UpdateRuntimeUserSettingsModel"/>
            foreach (ViewerWindowType windowType in EnumExtension.GetValues<ViewerWindowType>())
            {
                if (windowManager.WindowInitialized(windowType))
                {
                    UserSettings.PopupLocations[windowType] = windowManager[windowType].RelativeLocation.FromPoint();
                }
                UserSettings.PopupStatus[windowType] = windowManager.WindowOpened(windowType);
            }
        }

        /// <summary>
        /// Called once after the graphics device is ready
        /// to load any static graphics content, background
        /// processes haven't started yet.
        /// </summary>
        internal void Initialize(bool preservePlayerTrainData)
        {
            #region Input Command Controller
            KeyboardInputGameComponent keyboardInputGameComponent = new KeyboardInputGameComponent(Game);
            KeyboardInputHandler<UserCommand> keyboardInput = new KeyboardInputHandler<UserCommand>();
            keyboardInput.Initialize(UserSettings.KeyboardSettings.UserCommands, keyboardInputGameComponent, UserCommandController);

            MouseInputGameComponent mouseInputGameComponent = new MouseInputGameComponent(Game);
            MouseInputHandler<UserCommand> mouseInput = new MouseInputHandler<UserCommand>();
            mouseInput.Initialize(mouseInputGameComponent, keyboardInputGameComponent, UserCommandController);

            RailDriverInputGameComponent railDriverInputGameComponent = new RailDriverInputGameComponent(Game, UserSettings.RailDriverSettings.CalibrationSettings);
            RailDriverInputHandler<UserCommand> railDriverInput = new RailDriverInputHandler<UserCommand>();
            railDriverInput.Initialize(UserSettings.RailDriverSettings.UserCommands, railDriverInputGameComponent, UserCommandController);
            #endregion

            PlayerLocomotive ??= Simulator.InitialPlayerLocomotive();
            SelectedTrain = PlayerTrain;
            if (!preservePlayerTrainData)
                PlayerTrain.InitializePlayerTrainData();
            if (PlayerTrain.TrainType == TrainType.AiPlayerHosting)
            {
                Simulator.InitializeAiPlayerHosting();
            }

            SharedSMSFileManager.Initialize(TrackTypes.Count);

            TextureManager = new SharedTextureManager(this, Game.GraphicsDevice);

            AdjustCabHeight(DisplaySize.X, DisplaySize.Y);

            MaterialManager = new SharedMaterialManager(this);
            ShapeManager = new SharedShapeManager(this);
            SignalTypeDataManager = new SignalTypeDataManager(this);

            windowManager = WindowManager.Initialize<UserCommand, ViewerWindowType>(Game, UserCommandController.AddTopLayerController());
            windowManager.MultiLayerModalWindows = true;
            windowManager.WindowOpacity = 0.4f;
            windowManager.OnModalWindow += WindowManager_OnModalWindow;
            windowManager.SetLazyWindows(ViewerWindowType.QuitWindow, new Lazy<FormBase>(() =>
            {
                return new QuitWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.QuitWindow].ToPoint(), this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.HelpWindow, new Lazy<FormBase>(() =>
            {
                return new HelpWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.HelpWindow].ToPoint(), UserSettings, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.ActivityWindow, new Lazy<FormBase>(() =>
            {
                return new ActivityWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.ActivityWindow].ToPoint(), this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.CompassWindow, new Lazy<FormBase>(() =>
            {
                return new CompassWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.CompassWindow].ToPoint(), this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.SwitchWindow, new Lazy<FormBase>(() =>
            {
                return new SwitchWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.SwitchWindow].ToPoint(), ToggleRelativeJunction);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.EndOfTrainDeviceWindow, new Lazy<FormBase>(() =>
            {
                return new EndOfTrainDeviceWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.EndOfTrainDeviceWindow].ToPoint());
            }));
            windowManager.SetLazyWindows(ViewerWindowType.NextStationWindow, new Lazy<FormBase>(() =>
            {
                return new NextStationWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.NextStationWindow].ToPoint());
            }));
            windowManager.SetLazyWindows(ViewerWindowType.DetachTimetableTrainWindow, new Lazy<FormBase>(() =>
            {
                return new TimetableDetachWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.DetachTimetableTrainWindow].ToPoint());
            }));
            windowManager.SetLazyWindows(ViewerWindowType.TrainListWindow, new Lazy<FormBase>(() =>
            {
                return new TrainListWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.TrainListWindow].ToPoint(), this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.MultiPlayerWindow, new Lazy<FormBase>(() =>
            {
                return new MultiPlayerWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.MultiPlayerWindow].ToPoint());
            }));
            windowManager.SetLazyWindows(ViewerWindowType.DistributedPowerWindow, new Lazy<FormBase>(() =>
            {
                return new DistributedPowerWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.DistributedPowerWindow].ToPoint(), UserSettings, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.DrivingTrainWindow, new Lazy<FormBase>(() =>
            {
                return new DrivingTrainWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.DrivingTrainWindow].ToPoint(), UserSettings, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.PauseOverlay, new Lazy<FormBase>(() =>
            {
                return new PauseOverlay(windowManager, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.TrainOperationsWindow, new Lazy<FormBase>(() =>
            {
                return new TrainOperationsWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.TrainOperationsWindow].ToPoint(), this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.CarOperationsWindow, new Lazy<FormBase>(() =>
            {
                return new CarOperationsWindow(windowManager, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.TrackMonitorWindow, new Lazy<FormBase>(() =>
            {
                return new TrackMonitorWindow(windowManager, UserSettings.PopupLocations[ViewerWindowType.TrackMonitorWindow].ToPoint());
            }));
            windowManager.SetLazyWindows(ViewerWindowType.MultiPlayerMessagingWindow, new Lazy<FormBase>(() =>
            {
                return new MultiPlayerMessaging(windowManager, UserSettings.PopupLocations[ViewerWindowType.MultiPlayerMessagingWindow].ToPoint());
            }));
            windowManager.SetLazyWindows(ViewerWindowType.NotificationOverlay, new Lazy<FormBase>(() =>
            {
                return new NotificationOverlay(windowManager);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.DebugOverlay, new Lazy<FormBase>(() =>
            {
                return new DebugOverlay(windowManager, UserSettings, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.CarIdentifierOverlay, new Lazy<FormBase>(() =>
            {
                return new CarIdentifierOverlay(windowManager, UserSettings, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.LocationsOverlay, new Lazy<FormBase>(() =>
            {
                return new LocationOverlay(windowManager, UserSettings, this);
            }));
            windowManager.SetLazyWindows(ViewerWindowType.TrackItemOverlay, new Lazy<FormBase>(() =>
            {
                return new TrackDebugOverlay(windowManager, UserSettings, this);
            }));

            Game.Components.Add(windowManager);

            dataDump = new InfoDisplay(this);

            World = new World(this, Simulator.ClockTime);
            BindReplayOperations();

            ViewerSounds = new SoundSource(soundSource => (new[]
            {
                new SoundStream(soundSource, soundStream => (new[]
                {
                    new DiscreteSoundTrigger(soundStream, TrainEvent.TakeScreenshot, Sound.SoundCommand.Precompiled(Path.Combine(ContentPath, "TakeScreenshot.wav"), soundStream)),
                })),
            }));
            SoundProcess.AddSoundSource(this, ViewerSounds);
            Simulator.Confirmer.PlayErrorSound += (s, e) =>
            {
                World.GameSounds?.HandleEvent(TrainEvent.ControlError);
            };
            Simulator.Confirmer.DisplayMessage += (s, e) => (windowManager[ViewerWindowType.NotificationOverlay] as NotificationOverlay).AddMessage(e.Key, e.Text, e.Duration);

            if (Simulator.PlayerLocomotive.HasFront3DCab || Simulator.PlayerLocomotive.HasRear3DCab)
            {
                ThreeDimCabCamera.Enabled = true;
                ThreeDimCabCamera.Activate();
            }
            else if (Simulator.PlayerLocomotive.HasFrontCab || Simulator.PlayerLocomotive.HasRearCab)
                CabCamera.Activate();
            else
                CameraActivate();

            // Prepare the world to be loaded and then load it from the correct thread for debugging/tracing purposes.
            // This ensures that a) we have all the required objects loaded when the 3D view first appears and b) that
            // all loading is performed on a single thread that we can handle in debugging and tracing.
            World.LoadPrep();
            MaterialManager.LoadPrep();
            LoadMemoryThreshold = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - 512;
            Load();

            // MUST be after loading is done! (Or we try and load shapes on the main thread.)
            PlayerLocomotiveViewer = World.Trains.GetViewer(PlayerLocomotive);

            #region UserCommmands
            if (MultiPlayerManager.IsMultiPlayer())
            {
                UserCommandController.AddEvent(UserCommand.GamePauseMenu, KeyEventType.KeyPressed, () => Simulator.Confirmer?.Information(Catalog.GetString("In multiplayer mode, use Alt-F4 to quit directly")));
                UserCommandController.AddEvent(UserCommand.GameMultiPlayerTexting, KeyEventType.KeyPressed, () =>
                {
                    windowManager[ViewerWindowType.MultiPlayerMessagingWindow].ToggleVisibility();
                });
            }
            else
            {
                UserCommandController.AddEvent(UserCommand.GamePauseMenu, KeyEventType.KeyPressed, () =>
                {
                    Pause(!windowManager[ViewerWindowType.QuitWindow].Visible);
                });
                UserCommandController.AddEvent(UserCommand.GamePause, KeyEventType.KeyPressed, ToggleGamePause);
                UserCommandController.AddEvent(UserCommand.DebugSpeedUp, KeyEventType.KeyPressed, () =>
                {
                    Simulator.GameSpeed *= 1.5f;
                    Simulator.Confirmer.ConfirmWithPerCent(CabControl.SimulationSpeed, CabSetting.Increase, Simulator.GameSpeed * 100);
                });
                UserCommandController.AddEvent(UserCommand.DebugSpeedDown, KeyEventType.KeyPressed, () =>
                {
                    Simulator.GameSpeed /= 1.5f;
                    Simulator.Confirmer.ConfirmWithPerCent(CabControl.SimulationSpeed, CabSetting.Decrease, Simulator.GameSpeed * 100);
                });
                UserCommandController.AddEvent(UserCommand.DebugSpeedReset, KeyEventType.KeyPressed, () =>
                {
                    Simulator.GameSpeed = 1;
                    Simulator.Confirmer.ConfirmWithPerCent(CabControl.SimulationSpeed, CabSetting.Off, Simulator.GameSpeed * 100);
                });
            }
            if (MultiPlayerManager.IsMultiPlayer() || (UserSettings.MultiPlayer && Simulator.Confirmer != null))
            {
                UserCommandController.AddEvent(UserCommand.DisplayMultiPlayerWindow, KeyEventType.KeyPressed, () =>
                {
                    windowManager[ViewerWindowType.MultiPlayerWindow].ToggleVisibility();
                });
            }
            UserCommandController.AddEvent(UserCommand.DisplayHUD, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.DebugOverlay].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.GameFullscreen, KeyEventType.KeyPressed, RenderProcess.ToggleFullScreen);
            UserCommandController.AddEvent(UserCommand.GameSave, KeyEventType.KeyPressed, async delegate (UserCommandArgs userCommandArgs)
            {
                userCommandArgs.Handled = true;
                await Game.State.Save().ConfigureAwait(false);
            });
            UserCommandController.AddEvent(UserCommand.DisplayHelpWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.HelpWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayTrackMonitorWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.TrackMonitorWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayTrainDrivingWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.DrivingTrainWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplaySwitchWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                windowManager[ViewerWindowType.SwitchWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayTrainOperationsWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                windowManager[ViewerWindowType.TrainOperationsWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayDistributedPowerWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.DistributedPowerWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayNextStationWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                windowManager[ViewerWindowType.NextStationWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayCompassWindow, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                windowManager[ViewerWindowType.CompassWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DebugTracks, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.TrackItemOverlay].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DebugSignalling, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                //
            });
            UserCommandController.AddEvent(UserCommand.DisplayTrainListWindow, KeyEventType.KeyPressed, () =>
            {
                windowManager[ViewerWindowType.TrainListWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayEOTListWindow, KeyEventType.KeyPressed, () =>
            {
                windowManager[ViewerWindowType.EndOfTrainDeviceWindow].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayStationLabels, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.LocationsOverlay].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.DisplayCarLabels, KeyEventType.KeyPressed, (UserCommandArgs userCommandArgs) =>
            {
                if (userCommandArgs is not ModifiableKeyCommandArgs)
                    windowManager[ViewerWindowType.CarIdentifierOverlay].ToggleVisibility();
            });
            UserCommandController.AddEvent(UserCommand.GameChangeCab, KeyEventType.KeyPressed, () => Log.RequestCabChange(TakeOverReplayForLiveInput));
            UserCommandController.AddEvent(UserCommand.CameraReset, KeyEventType.KeyPressed, () =>
            {
                CheckReplaying();
                Camera.InvalidateLiveCameraGesture();
                RecordCameraSelection(CameraReplayAction.Reset);
                Camera.Reset();
            });
            UserCommandController.AddEvent(UserCommand.CameraCab, KeyEventType.KeyPressed, () =>
            {
                if (CabCamera.IsAvailable || ThreeDimCabCamera.IsAvailable)
                {
                    CheckReplaying();
                    if (ThreeDimCabCamera.Enabled)
                        ThreeDimCabCamera.Activate();
                    else
                        CabCamera.Activate();
                }
                else
                {
                    Simulator.Confirmer.Warning(Catalog.GetString("Cab view not available"));
                }
            });
            UserCommandController.AddEvent(UserCommand.CameraToggleThreeDimensionalCab, KeyEventType.KeyPressed, () =>
            {
                if (!CabCamera.IsAvailable)
                {
                    Simulator.Confirmer.Warning(Catalog.GetString("This car doesn't have a 2D cab"));
                }
                else if (!ThreeDimCabCamera.IsAvailable)
                {
                    Simulator.Confirmer.Warning(Catalog.GetString("This car doesn't have a 3D cab"));
                }
                else
                {
                    CheckReplaying();
                    ThreeDimCabCamera.Enabled = !ThreeDimCabCamera.Enabled;
                    RecordCameraSelection(ThreeDimCabCamera.Enabled ? CameraReplayAction.EnableCab3D : CameraReplayAction.DisableCab3D);
                    if (ThreeDimCabCamera.Enabled && Camera == CabCamera)
                        ThreeDimCabCamera.Activate();
                    else if (!ThreeDimCabCamera.Enabled && Camera == ThreeDimCabCamera)
                        CabCamera.Activate();
                }
            });
            UserCommandController.AddEvent(UserCommand.CameraOutsideFront, KeyEventType.KeyPressed, UseFrontCamera);
            UserCommandController.AddEvent(UserCommand.CameraOutsideRear, KeyEventType.KeyPressed, () =>
            {
                CheckReplaying();
                BackCamera.Activate();
            });
            UserCommandController.AddEvent(UserCommand.CameraJumpingTrains, KeyEventType.KeyPressed, RandomSelectTrain);
            UserCommandController.AddEvent(UserCommand.CameraVibrate, KeyEventType.KeyPressed, () =>
            {
                UserSettings.VibrationLevel = (UserSettings.VibrationLevel + 1) % 4;
                Simulator.Confirmer.Message(ConfirmLevel.Information, Catalog.GetString($"Vibrating at level {UserSettings.VibrationLevel}"));
            });
            UserCommandController.AddEvent(UserCommand.DebugToggleConfirmations, KeyEventType.KeyPressed, () =>
            {
                Simulator.UserSettings.Confirmations = !Simulator.UserSettings.Confirmations;
                Simulator.Confirmer.Message(ConfirmLevel.Warning, Simulator.UserSettings.Confirmations ? Catalog.GetString("Confirmations visible") : Catalog.GetString("Confirmations suppressed"));
            });
            UserCommandController.AddEvent(UserCommand.CameraJumpBackPlayer, KeyEventType.KeyPressed, () =>
            {
                ChangeSelectedTrain(PlayerTrain);
                CameraActivate();
            });
            UserCommandController.AddEvent(UserCommand.CameraTrackside, KeyEventType.KeyPressed, () =>
            {
                CheckReplaying();
                TracksideCamera.Activate();
            });
            UserCommandController.AddEvent(UserCommand.CameraSpecialTracksidePoint, KeyEventType.KeyPressed, () =>
            {
                CheckReplaying();
                SpecialTracksideCamera.Activate();
            });
            UserCommandController.AddEvent(UserCommand.CameraPassenger, KeyEventType.KeyPressed, () =>
            {
                if (PassengerCamera.IsAvailable)
                {
                    CheckReplaying();
                    PassengerCamera.Activate();
                }
            });
            UserCommandController.AddEvent(UserCommand.CameraBrakeman, KeyEventType.KeyPressed, () =>
            {
                CheckReplaying();
                BrakemanCamera.Activate();
            });
            UserCommandController.AddEvent(UserCommand.CameraFree, KeyEventType.KeyPressed, () =>
            {
                CheckReplaying();
                CreateFreeRoamViewpoint();
                Simulator.Confirmer.Message(ConfirmLevel.None, Catalog.GetPluralString(
                    "{0} viewpoint stored. Use Shift+8 to restore viewpoints.", "{0} viewpoints stored. Use Shift+8 to restore viewpoints.", FreeRoamCameraList.Count - 1));
            });
            UserCommandController.AddEvent(UserCommand.CameraPreviousFree, KeyEventType.KeyPressed, () =>
            {
                if (FreeRoamCameraList.Count > 0)
                {
                    CheckReplaying();
                    RecordCameraSelection(CameraReplayAction.RecallFreeRoam);
                    ChangeToPreviousFreeRoamCamera();
                }
            });
            UserCommandController.AddEvent(UserCommand.CameraHeadOutForward, KeyEventType.KeyPressed, () =>
            {
                if (HeadOutForwardCamera.IsAvailable)
                {
                    CheckReplaying();
                    HeadOutForwardCamera.Activate();
                }
            });
            UserCommandController.AddEvent(UserCommand.CameraHeadOutBackward, KeyEventType.KeyPressed, () =>
            {
                if (HeadOutBackCamera.IsAvailable)
                {
                    CheckReplaying();
                    HeadOutBackCamera.Activate();
                }
            });
            UserCommandController.AddEvent(UserCommand.GameExternalCabController, KeyEventType.KeyPressed, () => UserCommandController.Send(CommandControllerInput.Activate));
            RegisterTrainRequestBindings();

            UserCommandController.AddEvent(UserCommand.GameMultiPlayerDispatcher, KeyEventType.KeyPressed, ToggleDispatcherView);
            UserCommandController.AddEvent(UserCommand.DebugSoundForm, KeyEventType.KeyPressed, () => SoundDebugFormEnabled = !SoundDebugFormEnabled);
            UserCommandController.AddEvent(UserCommand.CameraJumpSeeSwitch, KeyEventType.KeyPressed, () =>
            {
                //TODO 20220322 select items in new dispatcher 
                //if (Program.DebugViewer != null && Program.DebugViewer.Enabled && (Program.DebugViewer.SwitchPickedItem != null || Program.DebugViewer.SignalPickedItem != null))
                //{
                //    WorldLocation location = Program.DebugViewer.SwitchPickedItem?.Item != null ? Program.DebugViewer.SwitchPickedItem.Item.UiD.Location.ChangeElevation(8) : Program.DebugViewer.SignalPickedItem.Item.Location.ChangeElevation(8);
                //    if (FreeRoamCameraList.Count == 0)
                //        CreateFreeRoamViewpoint();
                //    FreeRoamCamera.SetLocation(location);
                //    //FreeRoamCamera
                //    FreeRoamCamera.Activate();
                //}
            });
            UserCommandController.AddEvent(UserCommand.DebugDumpKeymap, KeyEventType.KeyPressed, () =>
            {
                string textPath = Path.Combine(UserSettings.LogFilePath, "KeyboardMap.txt");
                UserSettings.KeyboardSettings.UserCommands.DumpToText(textPath);
                Simulator.Confirmer.PlainTextMessage(ConfirmLevel.Message, Catalog.GetString("Keyboard map list saved to '{0}'.", textPath), 10);

                string graphicPath = Path.Combine(UserSettings.LogFilePath, "KeyboardMap.png");
                KeyboardMap.DumpToGraphic(UserSettings.KeyboardSettings.UserCommands, graphicPath);
                Simulator.Confirmer.PlainTextMessage(ConfirmLevel.Message, Catalog.GetString("Keyboard map image saved to '{0}'.", graphicPath), 10);
            });

            UserCommandController.AddEvent(UserCommand.ControlOdoMeterDisplayMode, KeyEventType.KeyPressed, () =>
            {
                UserSettings.OdometerShortDistances = !UserSettings.OdometerShortDistances;
                Simulator.Confirmer.Confirm(CabControl.Odometer, UserSettings.OdometerShortDistances ? "Short distance Measure mode" : "Long distance mode");
            });

            // Turntable commands
            if (Simulator.MovingTables.Count != 0)
            {
                UserCommandController.AddEvent(UserCommand.ControlTurntableClockwise, KeyEventType.KeyPressed, () => PressMovingTableKey(true));
                UserCommandController.AddEvent(UserCommand.ControlTurntableClockwise, KeyEventType.KeyReleased,
                    () => Log.HandleMovingTableInput(Simulator.ActiveMovingTable, false, true, TakeOverReplayForLiveInput));
                UserCommandController.AddEvent(UserCommand.ControlTurntableCounterclockwise, KeyEventType.KeyPressed, () => PressMovingTableKey(false));
                UserCommandController.AddEvent(UserCommand.ControlTurntableCounterclockwise, KeyEventType.KeyReleased,
                    () => Log.HandleMovingTableInput(Simulator.ActiveMovingTable, false, false, TakeOverReplayForLiveInput));
            }
            UserCommandController.AddEvent(UserCommand.GameAutopilotMode, KeyEventType.KeyPressed, () =>
            {
                switch (PlayerLocomotive.Train.TrainType)
                {
                    case TrainType.AiPlayerHosting:
                        TakeOverReplayForLiveInput();
                        if (((AITrain)PlayerLocomotive.Train).SwitchToPlayerControl())
                        {
                            Simulator.Confirmer.Message(ConfirmLevel.Information, Catalog.GetString("Switched to player control"));
                            ActivityEvaluation.Instance.StopAutoPilotTime();
                        }
                        break;
                    case TrainType.AiPlayerDriven:
                        if (PlayerLocomotive.Train.ControlMode == TrainControlMode.Manual)
                            Simulator.Confirmer.Message(ConfirmLevel.Warning, Catalog.GetString("You can't switch from manual to autopilot mode"));
                        else
                        {
                            TakeOverReplayForLiveInput();
                            if (((AITrain)PlayerLocomotive.Train).SwitchToAutopilotControl())
                            {
                                Simulator.Confirmer.Message(ConfirmLevel.Information, Catalog.GetString("Switched to autopilot"));
                                ActivityEvaluation.Instance.StartAutoPilotTime();
                            }
                        }
                        break;
                }
            });
            UserCommandController.AddEvent(UserCommand.GameScreenshot, KeyEventType.KeyPressed, () =>
            {
                if (Visibility == VisibilityState.Visible) // Ensure we only get one screenshot.
                    SaveScreenshot = true;
            });
            #endregion

            if (MultiPlayerManager.IsMultiPlayer())
            {
                //In Multiplayer, I maybe the helper, but I can request to be the controller
                UserCommandController.AddEvent(UserCommand.GameRequestControl, KeyEventType.KeyPressed, MultiPlayerManager.RequestControl);
            }

            UserCommandController.AddEvent(UserCommand.DebugLockShadows, KeyEventType.KeyPressed, () => lockShadows = !lockShadows);
            UserCommandController.AddEvent(UserCommand.DebugLogRenderFrame, KeyEventType.KeyPressed, () => logRenderFrame = true);
            UserCommandController.AddEvent(UserCommand.GameUncoupleWithMouse, KeyEventType.KeyDown, () => { uncoupleWithMouseActive = true; forceMouseVisible = true; });
            UserCommandController.AddEvent(UserCommand.GameUncoupleWithMouse, KeyEventType.KeyReleased, () => { uncoupleWithMouseActive = false; forceMouseVisible = false; });

            UserCommandController.AddEvent(CommonUserCommand.PointerDown, (UserCommandArgs userCommandArgs, GameTime gameTime, KeyModifiers modifiers) =>
            {
                PointerCommandArgs pointerCommandArgs = userCommandArgs as PointerCommandArgs;
                Vector3 nearsource = new Vector3(pointerCommandArgs.Position.X, pointerCommandArgs.Position.Y, 0f);
                Vector3 farsource = new Vector3(pointerCommandArgs.Position.X, pointerCommandArgs.Position.Y, 1f);
                Matrix world = Matrix.CreateTranslation(0, 0, 0);
                ref readonly Viewport viewport = ref RenderProcess.Viewport;
                Vector3 nearPoint = viewport.Unproject(nearsource, Camera.XnaProjection, Camera.XnaView, world);
                Vector3 farPoint = viewport.Unproject(farsource, Camera.XnaProjection, Camera.XnaView, world);
                forceMouseVisible = true;
                if (!Simulator.GamePaused)
                {
                    if (uncoupleWithMouseActive)
                    {
                        TryUncoupleAt(nearPoint, farPoint);
                    }
                    if (modifiers.HasFlag(UserSettings.KeyboardSettings.GameSwitchWithMouseModifier))
                    {
                        TryThrowSwitchAt(nearPoint, farPoint);
                    }
                }
            });
            UserCommandController.AddEvent(CommonUserCommand.PointerReleased, (UserCommandArgs, GameTime) =>
            {
                forceMouseVisible = false;
            });
            UserCommandController.AddEvent(CommonUserCommand.PointerMoved, (UserCommandArgs, GameTime) =>
            {
                mouseVisibleTillRealTime = RealTime + 1;
            });

            //only add here at the end, so they do not fire during load process already
            Game.Components.Add(keyboardInputGameComponent);
            Game.Components.Add(mouseInputGameComponent);
            Game.Components.Add(railDriverInputGameComponent);

            foreach (ViewerWindowType windowType in EnumExtension.GetValues<ViewerWindowType>())
            {
                if (UserSettings.PopupStatus[windowType] &&
                    (windowType is not ViewerWindowType.QuitWindow
                    and not ViewerWindowType.ActivityWindow
                    and not ViewerWindowType.PauseOverlay
                    and not ViewerWindowType.CarOperationsWindow
                    and not ViewerWindowType.MultiPlayerMessagingWindow))
                    windowManager[windowType].Open();
            }
            windowManager[ViewerWindowType.NotificationOverlay].Open();
            Simulator.ActivityRun?.OnEventTriggered += ActivityRun_OnEventTriggered;
        }

        private void WindowManager_OnModalWindow(object sender, ModalWindowEventArgs e)
        {
            forceMouseVisible = e.ModalWindowOpen;
        }

        private void ToggleDispatcherView()
        {
            if (null == dispatcherThread)
            {
                dispatcherThread = new Thread(StartDispatcherViewThread);
                dispatcherThread.Start();
            }
            else
            {
                dispatcherWindow?.BringToFront();
            }
        }

        private void StartDispatcherViewThread()
        {
            ProfileDispatcherSettingsModel dispatcherSettings = Task.Run(async () => await UserSettings.Parent.LoadSettingsModel<ProfileDispatcherSettingsModel>(CancellationToken.None).ConfigureAwait(true)).Result;
            using (Dispatcher.DispatcherWindow dispatcherWindow = new Dispatcher.DispatcherWindow(UserSettings, dispatcherSettings))
            {
                this.dispatcherWindow = dispatcherWindow;
                dispatcherWindow.Run();
            }
            dispatcherThread = null;
            dispatcherWindow = null;
        }

        internal void UseFrontCamera()
        {
            CheckReplaying();
            FrontCamera.Activate();
        }

        private void CreateFreeRoamViewpoint()
        {
            RecordCameraSelection(CameraReplayAction.CreateFreeRoam);
            // Index 0 is the active viewpoint. Keep a second copy on first use so there is a viewpoint to restore.
            if (FreeRoamCameraList.Count == 0)
                FreeRoamCameraList.Insert(0, new FreeRoamCamera(this, Camera));
            FreeRoamCameraList.Insert(0, new FreeRoamCamera(this, Camera));
            FreeRoamCamera.Activate();
        }

        public void ChangeToPreviousFreeRoamCamera()
        {
            if (Camera == FreeRoamCamera)
            {
                // If 8 is the current camera, rotate the list and then activate a different camera.
                RotateFreeRoamCameraList();
                FreeRoamCamera.Activate();
            }
            else
            {
                FreeRoamCamera.Activate();
                RotateFreeRoamCameraList();
            }
        }

        private void RotateFreeRoamCameraList()
        {
            // Rotate list moving 1 to 0 etc. (by adding 0 to end, then removing 0)
            FreeRoamCameraList.Add(FreeRoamCamera);
            FreeRoamCameraList.RemoveAt(0);
        }

        public void ChangeSelectedTrain(Train selectedTrain)
        {
            if (selectedTrain != SelectedTrain)
            {
                CheckReplaying();
                Camera?.InvalidateLiveCameraGesture();
                Log.RecordCameraActivity();
            }
            SelectedTrain = selectedTrain;
        }

        public void AdjustCabHeight(int windowWidth, int windowHeight)
        {
            CabTextureInverseRatio = 0.75f; // start setting it to default
            // MSTS cab views are designed for 4:3 aspect ratio. This is the default. However a check is done with the actual
            // cabview texture. If this has a different aspect ratio, that one is considered
            // For wider screens (e.g. 16:9), the height of the cab view before adjustment exceeds the height of the display.
            // The user can decide how much of this excess to keep. Setting of 0 keeps all the excess and 100 keeps none.

            // <CSComment> If the aspect ratio of the viewing window is greater than the aspect ratio of the cabview texture file
            // it is either possible to stretch the cabview texture file or to leave the proportions unaltered and to vertically pan
            // the screen
            if (CabCamera.IsAvailable)
            {
                var cabTextureFileName = PlayerLocomotive.CabViews[PlayerLocomotive.UsingRearCab ? CabViewType.Rear : CabViewType.Front].CVFFile.Views2D[0];
                var cabTextureInverseRatio = ComputeCabTextureInverseRatio(cabTextureFileName);
                if (cabTextureInverseRatio != -1)
                    CabTextureInverseRatio = cabTextureInverseRatio;
            }
            int unstretchedCabHeightPixels = (int)(CabTextureInverseRatio * windowWidth);
            int unstretchedCabWidthPixels = (int)(windowHeight / CabTextureInverseRatio);
            float windowInverseRatio = (float)windowHeight / windowWidth;
            if (Letterbox2DCab)
            {
                CabWidthPixels = Math.Min((int)Math.Round(windowHeight / CabTextureInverseRatio), windowWidth);
                CabHeightPixels = Math.Min((int)Math.Round(windowWidth * CabTextureInverseRatio), windowHeight);
                CabXLetterboxPixels = (windowWidth - CabWidthPixels) / 2;
                CabYLetterboxPixels = (windowHeight - CabHeightPixels) / 2;
                CabExceedsDisplay = CabExceedsDisplayHorizontally = CabXOffsetPixels = CabYOffsetPixels = 0;
            }
            else
            {
                if (windowInverseRatio == CabTextureInverseRatio)
                {
                    // nice, window aspect ratio and cabview aspect ratio are identical
                    CabExceedsDisplay = 0;
                    CabExceedsDisplayHorizontally = 0;
                }
                else if (windowInverseRatio < CabTextureInverseRatio)
                {
                    // screen is wide-screen, so can choose between vertical scroll or horizontal stretch
                    CabExceedsDisplay = (int)((unstretchedCabHeightPixels - windowHeight) * ((100 - UserSettings.Cab2DStretch) / 100f));
                    CabExceedsDisplayHorizontally = 0;
                }
                else
                {
                    // must scroll horizontally
                    CabExceedsDisplay = 0;
                    CabExceedsDisplayHorizontally = unstretchedCabWidthPixels - windowWidth;
                }
                CabHeightPixels = windowHeight + CabExceedsDisplay;
                CabYOffsetPixels = -CabExceedsDisplay / 2; // Initial value is halfway. User can adjust with arrow keys.
                CabWidthPixels = windowWidth + CabExceedsDisplayHorizontally;
                CabXOffsetPixels = CabExceedsDisplayHorizontally / 2;
                CabXLetterboxPixels = CabYLetterboxPixels = 0;
            }
            if (CabCamera.IsAvailable)
                CabCamera.Initialize();
        }

        private static float ComputeCabTextureInverseRatio(string cabTextureFileName)
        {
            float cabTextureInverseRatio = -1;

            var cabTexture = CabTextureManager.GetTexture(cabTextureFileName, false, false, out _, false);
            if (cabTexture != SharedMaterialManager.MissingTexture)
            {
                cabTextureInverseRatio = (float)cabTexture.Height / cabTexture.Width;
                // if square cab texture files with dimension of at least 1024 pixels are used, they are considered as stretched 4 : 3 ones
                if (cabTextureInverseRatio == 1 && cabTexture.Width >= 1024)
                    cabTextureInverseRatio = 0.75f;
            }
            return cabTextureInverseRatio;
        }

        public void Load()
        {
            World.Load();
        }

        public void Update(RenderFrame frame, double elapsedRealTime, bool advanceSimulation, bool holdPausedSimulation)
        {
            ArgumentNullException.ThrowIfNull(frame, nameof(frame));

            RealTime += elapsedRealTime;
            ElapsedTime elapsedTime = new ElapsedTime(Simulator.GetElapsedClockSeconds(elapsedRealTime), elapsedRealTime);

            if (advanceSimulation)
                HandleUserInput(elapsedTime);
            StartRequestedRecoverySegment();
            commandJournalSession?.NotifyRecordingStatus(Simulator.ClockTime);
            // We need to do it also here, because passing from manual to auto a ReverseFormation may be needed
            if (Camera is TrackingCamera && Camera.AttachedCar != null && Camera.AttachedCar.Train != null && Camera.AttachedCar.Train.FormationReversed)
            {
                Camera.AttachedCar.Train.FormationReversed = false;
                (Camera as TrackingCamera).SwapCameras();
            }
            if (advanceSimulation && (!holdPausedSimulation || !Simulator.GamePaused))
            {
                ReplayUpdateResult updateResult = Simulator.Update(Simulator.GetElapsedClockSeconds(elapsedRealTime), ReplayWaitMode.RealTime);
                WarnAboutJournalFidelityLimitations();
                if (updateResult.Status == ReplayPlaybackState.Complete && Log.JournalTakeoverReady && !AwaitingCommandJournalTakeover)
                    PrepareCommandJournalTakeover();
                elapsedTime = new ElapsedTime(updateResult.ConsumedClockSeconds, elapsedRealTime);
                Camera.AdvanceCameraReplay(Simulator.ClockTime);
                if (updateResult.Status is ReplayPlaybackState.Blocked or ReplayPlaybackState.Failed && !Simulator.GamePaused)
                {
                    Simulator.Confirmer.Warning(Catalog.GetString("Replay cannot continue at the current simulation state. Continue playing to take control."));
                    Pause(true);
                }
            }
            else
                elapsedTime = new ElapsedTime(0, elapsedRealTime);
            if (PlayerLocomotive.Train.BrakingTime == -2) // We just had a wagon with stuck brakes
            {
                LoadDefectCarSound(PlayerLocomotive.Train.Cars[-(int)PlayerLocomotive.Train.ContinuousBrakingTime], "BrakesStuck.sms");
            }

            if (MultiPlayerManager.IsMultiPlayer())
            {
                ////get key strokes and determine if some messages should be sent
                //MultiPlayerViewer.HandleUserInput();
                MultiPlayerManager.Instance().Update(elapsedTime);
            }

            UserCommandController.Send(CommandControllerInput.Speed, Speed.MeterPerSecond.FromMpS(PlayerLocomotive.SpeedMpS, Simulator.Instance.MetricUnits));

            // This has to be done also for stopped trains
            var cars = World.Trains.Cars;
            foreach (var car in cars)
                car.Value.UpdateSoundPosition();

            if (Log.PauseState == ReplayPauseState.Due)
            {
                OpenPauseMenu();
                Log.PauseState = ReplayPauseState.During;
            }
            if (Log.ReplayComplete)
            {
                if (!AwaitingCommandJournalTakeover)
                    FinishCameraReplayOverride();
                Simulator.Confirmer.PlainTextMessage(ConfirmLevel.Message, "Replay complete", 2);
                Log.ReplayComplete = false;
            }

            World.Update(elapsedTime);

            if (frame.IsScreenChanged)
                Camera.ScreenChanged();

            // Check if you need to swap camera
            if (Camera is TrackingCamera && Camera.AttachedCar != null && Camera.AttachedCar.Train != null && Camera.AttachedCar.Train.FormationReversed)
            {
                Camera.AttachedCar.Train.FormationReversed = false;
                (Camera as TrackingCamera).SwapCameras();
            }

            // Update camera first...
            Camera.Update(elapsedTime);
            // No above camera means we're allowed to auto-switch to cab view.
            if ((!Log.ReplayActive || Log.CameraReplaySuspended) && AbovegroundCamera == null && Camera.IsUnderground)
            {
                AbovegroundCamera = Camera;
                bool ViewingPlayer = true;

                if (Camera.AttachedCar != null)
                    ViewingPlayer = Camera.AttachedCar.Train == Simulator.PlayerLocomotive.Train;

                if ((Simulator.PlayerLocomotive.HasFront3DCab || Simulator.PlayerLocomotive.HasRear3DCab && ViewingPlayer) && !(Camera is CabCamera))
                {
                    ThreeDimCabCamera.Activate();
                }
                else if ((Simulator.PlayerLocomotive.HasFrontCab || Simulator.PlayerLocomotive.HasRearCab) && ViewingPlayer)
                {
                    CabCamera.Activate();
                }
                else
                {
                    Simulator.Confirmer.Warning(Catalog.GetString("Cab view not available"));
                }
            }
            else if ((!Log.ReplayActive || Log.CameraReplaySuspended) && AbovegroundCamera != null
                && Camera.AttachedCar != null
                && Camera.AttachedCar.Train == Simulator.PlayerLocomotive.Train)
            {
                // The AbovegroundCamera.Update() has been creating an odd sound issue when the locomotive is in the tunnel.
                // Allowing the update to take place when only in cab view solved the issue.
                if (Camera == CabCamera || Camera == ThreeDimCabCamera)
                    AbovegroundCamera.Update(elapsedTime);
                if (!AbovegroundCamera.IsUnderground)
                {
                    // But only if the user hasn't selected another camera!
                    if (Camera == CabCamera || Camera == ThreeDimCabCamera)
                        AbovegroundCamera.Activate();
                    AbovegroundCamera = null;
                }
            }

            if (!Log.ReplayControlsMovingTable)
                Simulator.ActiveMovingTable = FindActiveMovingTable();
            Log.ObserveMovingTableFrame();

            frame.PrepareFrame(this);
            Camera.PrepareFrame(frame, elapsedTime);
            frame.PrepareFrame(elapsedTime, lockShadows, logRenderFrame);
            World.PrepareFrame(frame, elapsedTime);
            Log.ObserveMovingTableFrame();
            dataDump.PrepareFrame(frame, elapsedTime);

            logRenderFrame = false;
            if (pauseWindow != (pauseWindow = Simulator.GamePaused))
            {
                windowManager[ViewerWindowType.PauseOverlay].Open();
            }

            // Camera notices
            if (currentCamera == (currentCamera = Camera) && currentCamera != null)
            {
                if (fieldOfView != (fieldOfView = Camera.FieldOfView))
                    (windowManager[ViewerWindowType.NotificationOverlay] as NotificationOverlay).AddNotice(Catalog.GetString($"FOV: {fieldOfView:F0}�"));
            }
            else
                fieldOfView = Camera?.FieldOfView ?? 0;
        }

        private void LoadDefectCarSound(TrainCar car, string filename)
        {
            var smsFilePath = Simulator.RouteFolder.ContentFolder.SoundFile(filename);
            if (!File.Exists(smsFilePath))
            {
                Trace.TraceWarning("Cannot find defect car sound file {0}", filename);
                return;
            }

            try
            {
                SoundProcess.AddSoundSource(this, new SoundSource(car as MSTSWagon, World.Trains.GetViewer(car), smsFilePath));
            }
            catch (Exception error)
            {
                Trace.WriteLine(new FileLoadException(smsFilePath, error));
            }
        }

        private void HandleUserInput(in ElapsedTime elapsedTime)
        {
            PlayerLocomotiveViewer?.HandleUserInput(elapsedTime);

            // TODO 2024-01-14 remove legacy code
            ////in the dispatcher window, when one clicks a train and "See in Game", will jump to see that train
            //if (Program.DebugViewer != null && Program.DebugViewer.ClickedTrain == true)
            //{
            //    Program.DebugViewer.ClickedTrain = false;
            //    if (SelectedTrain != Program.DebugViewer.PickedTrain)
            //    {
            //        SelectedTrain = Program.DebugViewer.PickedTrain;
            //        Simulator.AI.TrainListChanged = true;

            //        if (SelectedTrain.Cars == null || SelectedTrain.Cars.Count == 0)
            //            SelectedTrain = PlayerTrain;

            //        CameraActivate();
            //    }
            //}

            //in TrainSwitcher, when one clicks a train, Viewer will jump to see that train
            if (Simulator.TrainSwitcher.ClickedTrainFromList == true)
            {
                Simulator.TrainSwitcher.ClickedTrainFromList = false;
                Train pickedTrain = Simulator.TrainSwitcher.PickedTrainFromList;
                if (pickedTrain != SelectedTrain && pickedTrain?.Cars?.Count > 0)
                {
                    ChangeSelectedTrain(pickedTrain);
                    Simulator.AI.TrainListChanged = true;

                    CameraActivate();
                }
            }

            // reset cursor type when needed
            if (!(Camera is CabCamera) && !(Camera is CabCamera3D) && actualCursor != Cursors.Default)
                actualCursor = Cursors.Default;

            RenderProcess.IsMouseVisible = forceMouseVisible || RealTime < mouseVisibleTillRealTime;
        }

        /// <summary>
        /// If the player changes the camera during replay, then further replay of the camera is suspended.
        /// Replay and recording of non-camera commands such as controls continues.
        /// </summary>
        public void CheckReplaying()
        {
            if (Simulator.IsReplaying)
            {
                if (!Log.CameraReplaySuspended)
                {
                    Camera.CancelCameraReplayMotion();
                    Log.CameraReplaySuspended = true;
                    Simulator.Confirmer.Confirm(CabControl.Replay, CabSetting.Warn1);
                }
            }
        }

        /// <summary>
        /// Resume simulation replay. Keep the live view until replay ends because recorded camera selections may have been skipped.
        /// </summary>
        public void ResumeReplaying()
        {
            Log.ResumeReplay();
            Simulator.GamePaused = AwaitingCommandJournalTakeover || Simulator.ActivityRun?.PendingEvent == true;
        }

        /// <summary>
        /// Continues the retained replay suffix after the recovery cutoff, rather than taking live control.
        /// </summary>
        public void ContinueReplay()
        {
            if (AwaitingCommandJournalTakeover)
                return;
            Log.ContinueReplay();
            ResumeReplaying();
        }

        /// <summary>
        /// Abandons queued replay operations and elapsed debt before a live control changes simulation state.
        /// </summary>
        public void TakeOverReplay()
        {
            AwaitingCommandJournalTakeover = false;
            bool interruptedCameraMotion = Camera?.HasCameraReplayMotion == true;
            Camera?.CancelCameraReplayMotion();
            Log.TakeOverReplay();
            if (interruptedCameraMotion)
                Log.RecordCameraActivity();
            if (Log.CameraReplaySuspended)
                FinishCameraReplayOverride();
            else if (Camera != null)
                UpdateLiveCabOccupancy(Camera);
        }

        private void WarnAboutJournalFidelityLimitations()
        {
            if (!journalWeatherWarningShown && Log.JournalWeatherLimitationClock.HasValue)
            {
                journalWeatherWarningShown = true;
                Simulator.Confirmer.Message(ConfirmLevel.Warning,
                    Catalog.GetString("Some weather effects could not be replayed. Train motion may differ from the original drive."));
            }
            if (!journalAdhesionWarningShown && Log.JournalAdhesionLimitationClock.HasValue)
            {
                journalAdhesionWarningShown = true;
                Simulator.Confirmer.Message(ConfirmLevel.Warning,
                    Catalog.GetString("The adhesion control was replayed, but wheel slip and train motion may differ from the original drive."));
            }
        }

        internal void PrepareCommandJournalTakeover()
        {
            if (!Log.JournalTakeoverReady)
                throw new InvalidOperationException("Command journal playback has not reached its endpoint.");
            WarnAboutJournalFidelityLimitations();
            AwaitingCommandJournalTakeover = true;
            Simulator.GamePaused = true;
            Log.PauseState = ReplayPauseState.During;
            UserCommandController<UserCommand> recoveryInput = UserCommandController.AddTopLayerController();
            foreach (UserCommand command in Enum.GetValues<UserCommand>())
            {
                if (command is UserCommand.ControlTrainBrakeIncrease or UserCommand.ControlTrainBrakeDecrease or UserCommand.ControlTrainBrakeZero
                    or UserCommand.ControlThrottleIncrease or UserCommand.ControlThrottleDecrease
                    or UserCommand.DisplayHUD or UserCommand.DisplayHUDScrollUp or UserCommand.DisplayHUDScrollDown
                    or UserCommand.DisplayHUDScrollLeft or UserCommand.DisplayHUDScrollRight or UserCommand.DisplayHUDPageUp or UserCommand.DisplayHUDPageDown
                    or UserCommand.GamePauseMenu or UserCommand.GameQuit or UserCommand.GameSave)
                    continue;
                foreach (KeyEventType edge in Enum.GetValues<KeyEventType>())
                    recoveryInput.AddEvent(command, edge, (UserCommandArgs args) =>
                    {
                        if (AwaitingCommandJournalTakeover)
                            args.Handled = true;
                    });
            }
            foreach (AnalogUserCommand command in Enum.GetValues<AnalogUserCommand>())
            {
                recoveryInput.AddEvent(command, (UserCommandArgs args, GameTime gameTime) =>
                {
                    if (AwaitingCommandJournalTakeover)
                        args.Handled = true;
                });
            }
            foreach (CommonUserCommand command in Enum.GetValues<CommonUserCommand>())
            {
                recoveryInput.AddEvent(command, (UserCommandArgs args) =>
                {
                    if (AwaitingCommandJournalTakeover)
                        args.Handled = true;
                });
            }
            Trace.TraceInformation(FormattableString.Invariant($"Command journal playback endpoint: clock={Simulator.ClockTime:R}, brake={Simulator.PlayerLocomotive.TrainBrakeController.CurrentValue:R}."));
            Simulator.Confirmer.Message(ConfirmLevel.Information,
                !Log.ReplayCutoff ? Catalog.GetString("Checkpoint replay paused. Use the train brake keys or a supported throttle key to take control.")
                : Simulator.ActivityRun?.PendingEvent == true
                    ? Catalog.GetString("Recovery paused at an Activity message. Use Resume in that message to take control without starting a new recording.")
                : Simulator.ActivityType is ActivityType.Explorer or ActivityType.ExploreActivity && UserSettings.RecoveryRecording
                    ? Catalog.GetString("Recovery paused. Use the train brake keys or a supported throttle key to take control and start a new recording.")
                    : Catalog.GetString("Recovery paused. Use the train brake keys or a supported throttle key to take control without recording."));
        }

        internal string RecoveryRecordingStatus => AwaitingCommandJournalTakeover ? Catalog.GetString("Recovery: paused for takeover")
            : commandJournalSession != null ? (commandJournalSession.RecordingActive
                ? Catalog.GetString("Recovery: recording") : Catalog.GetString("Recovery: recording stopped early"))
            : commandJournalStartFailed ? Catalog.GetString("Recovery: recording failed to start")
            : !UserSettings.RecoveryRecording ? Catalog.GetString("Recovery: recording disabled by profile")
            : Catalog.GetString("Recovery: recording unavailable for this session");

        internal Guid? RecoverySessionId => commandJournalSession?.SessionId;

        internal void BeginCommandJournalSession(CommandJournalRecording recording, Guid sessionId, string sessionFolder, FileStream sessionLease)
        {
            commandJournalSession = new CommandJournalSession(recording, Simulator.Confirmer, sessionId, sessionFolder);
            Game.FinishSessionShutdown = explicitQuit =>
            {
                using (sessionLease)
                {
                    commandJournalSession.DrainOnShutdown(explicitQuit, Log, Snapshot);
                }
            };
            Simulator.Confirmer.Message(ConfirmLevel.Information, Catalog.GetString("Recovery recording started."));
        }

        internal void NotifyCommandJournalStartFailure()
        {
            commandJournalStartFailed = true;
            Simulator.Confirmer.Message(ConfirmLevel.Warning,
                Catalog.GetString("Recovery recording could not start. You can still save the game manually."));
        }

        internal void RequestRecoverySegment() => recoverySegmentRequested = true;

        private void StartRequestedRecoverySegment()
        {
            if (!recoverySegmentRequested)
                return;

            recoverySegmentRequested = false;
            if (Game.SessionExitRequested || Game.UpdaterProcess.StopRequested)
                return;

            QuitWindow pauseMenu = (QuitWindow)windowManager[ViewerWindowType.QuitWindow];
            if (!pauseMenu.Visible || !Simulator.GamePaused || !CanRequestRecoverySegment || dispatcherThread != null
                || Game.State is not GameStateViewer3D state || state.SaveInProgress)
            {
                Simulator.Confirmer.Message(ConfirmLevel.Warning,
                    Catalog.GetString("Cannot start a recovery segment now. Keep the pause menu open, close the dispatcher, and wait for any save to finish."));
            }
            else
            {
                commandJournalSession.StartSuccessor(Log);
            }
        }

        internal void TakeOverRecoveredCommandJournal()
        {
            AwaitingCommandJournalTakeover = false;
            Simulator.GamePaused = Simulator.ActivityRun?.PendingEvent == true;
            if (Simulator.ActivityType == ActivityType.Activity)
            {
                TakeOverReplay();
                return;
            }
            if (!UserSettings.RecoveryRecording)
            {
                TakeOverReplay();
                Simulator.Confirmer.Message(ConfirmLevel.Information,
                    Catalog.GetString("You have control. Recovery recording is disabled in this profile."));
                return;
            }

            FileStream sessionLease = null;
            try
            {
                Guid sessionId = Guid.NewGuid();
                sessionLease = FreeTrainSimulator.Models.Recovery.RecoverySessionTrash.AcquireSessionLease(RuntimeInfo.RecoveryFolder, sessionId);
                string sessionFolder = Path.Combine(RuntimeInfo.RecoveryFolder, sessionId.ToString("N"));
                Directory.CreateDirectory(sessionFolder);
                string journalPath = Path.Combine(sessionFolder, "0001.journal");
                // Input and physics share the updater. Complete publication before releasing the triggering input.
                CommandJournalRecording recording = Log.BranchRecoveredCommandJournalAsync(journalPath,
                    Path.ChangeExtension(journalPath, ".baseline"), sessionId,
                    Camera == null ? null : Camera.Style is CameraStyle.Cab or CameraStyle.Cab3D, CancellationToken.None).GetAwaiter().GetResult();
                Trace.TraceInformation($"Command journal branch started: {journalPath}");
                BeginCommandJournalSession(recording, sessionId, sessionFolder, sessionLease);
                sessionLease = null;
            }
            catch (Exception error) when (CommandJournalSession.IsPublicationFailure(error))
            {
                TakeOverReplay();
                Trace.TraceWarning($"Command journal branch could not start: {error}");
                NotifyCommandJournalStartFailure();
            }
            finally
            {
                sessionLease?.Dispose();
            }
        }

        private void ToggleGamePause()
        {
            if (Simulator.GamePaused)
            {
                Log.ResumeReplay();
                Simulator.GamePaused = AwaitingCommandJournalTakeover || Log.ReplayCutoff || Simulator.ActivityRun?.PendingEvent == true;
            }
            else
            {
                Log.SuspendReplay();
                Simulator.GamePaused = true;
            }
        }

        internal void TakeOverReplayForLiveInput()
        {
            if (Log.ReplayOwnsInput)
                TakeOverReplay();
        }

        internal void ApplyUnsupportedSimulationCommand(string command, Action mutation)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(mutation);
            TakeOverReplayForLiveInput();
            Log.MarkReplayHistoryUnavailable(command);
            mutation();
        }

        private void RegisterTrainRequestBindings()
        {
            UserCommandController.AddEvent(UserCommand.GameSwitchAhead, KeyEventType.KeyPressed, () => ToggleRelativeJunctionFromKey(Direction.Forward));
            UserCommandController.AddEvent(UserCommand.GameSwitchBehind, KeyEventType.KeyPressed, () => ToggleRelativeJunctionFromKey(Direction.Backward));
            UserCommandController.AddEvent(UserCommand.GameClearSignalForward, KeyEventType.KeyPressed, () => PlayerTrain.RequestSignalPermission(Direction.Forward, TakeOverReplayForLiveInput));
            UserCommandController.AddEvent(UserCommand.GameClearSignalBackward, KeyEventType.KeyPressed, () => PlayerTrain.RequestSignalPermission(Direction.Backward, TakeOverReplayForLiveInput));
            UserCommandController.AddEvent(UserCommand.GameResetSignalForward, KeyEventType.KeyPressed, () => PlayerTrain.RequestResetSignal(Direction.Forward, TakeOverReplayForLiveInput));
            UserCommandController.AddEvent(UserCommand.GameResetSignalBackward, KeyEventType.KeyPressed, () => PlayerTrain.RequestResetSignal(Direction.Backward, TakeOverReplayForLiveInput));
            UserCommandController.AddEvent(UserCommand.GameSwitchManualMode, KeyEventType.KeyPressed, () => PlayerTrain.RequestToggleManualMode(TakeOverReplayForLiveInput));
            UserCommandController.AddEvent(UserCommand.GameResetOutOfControlMode, KeyEventType.KeyPressed, () => Log.RequestOutOfControlReset(TakeOverReplayForLiveInput));
        }

        internal void ShiftClockForLiveInput(double seconds)
        {
            if (seconds != 0)
            {
                string command = seconds > 0 ? UserCommand.DebugClockForwards.ToString() : UserCommand.DebugClockBackwards.ToString();
                ApplyUnsupportedSimulationCommand(command, () => Simulator.ClockTime += seconds);
            }
        }

        public void Pause(bool pause)
        {
            if (pause)
            {
                Log.SuspendReplay();
                OpenPauseMenu();
            }
            else
            {
                _ = windowManager[ViewerWindowType.QuitWindow].Close();
            }
        }

        private void OpenPauseMenu()
        {
            Simulator.GamePaused = true;
            _ = windowManager[ViewerWindowType.QuitWindow].Open();
        }

        private void PresentCabChange()
        {
            PlayerLocomotiveViewer = World.Trains.GetViewer(Simulator.PlayerLocomotive);
            if (PlayerLocomotiveViewer is MSTSLocomotiveViewer && (PlayerLocomotiveViewer as MSTSLocomotiveViewer).HasCabRenderer)
                AdjustCabHeight(DisplaySize.X, DisplaySize.Y);

            ThreeDimCabCamera.ChangeCab(Simulator.PlayerLocomotive);
            HeadOutForwardCamera.ChangeCab(Simulator.PlayerLocomotive);
            HeadOutBackCamera.ChangeCab(Simulator.PlayerLocomotive);

            // Live activation is recorded as a separate camera selection. During replay that entry owns
            // selection (and can be suspended), but the cameras still follow the new cab.
            if (!Log.ReplayActive)
            {
                if (!Simulator.PlayerLocomotive.HasFront3DCab && !Simulator.PlayerLocomotive.HasRear3DCab)
                    CabCamera.Activate();
                else
                    ThreeDimCabCamera.Activate();
            }
        }

        /// <summary>
        /// Called when switching player train
        /// </summary>
        private void PlayerLocomotiveChanged(object sender, EventArgs e)
        {
            PlayerLocomotiveViewer = World.Trains.GetViewer(Simulator.PlayerLocomotive);
            CabCamera.Activate(); // If you need anything else here the cameras should check for it.
            ThreeDimCabCamera.ChangeCab(Simulator.PlayerLocomotive);
            HeadOutForwardCamera.ChangeCab(Simulator.PlayerLocomotive);
            HeadOutBackCamera.ChangeCab(Simulator.PlayerLocomotive);
        }

        // change reference to player train when switching train in Timetable mode
        private void PlayerTrainChanged(object sender, PlayerTrainChangedEventArgs e)
        {
            if (SelectedTrain == e.PreviousTrain)
                SelectedTrain = e.CurrentTrain;
        }

        // display window for Timetable Player train detach actions
        private void RequestTimetableDetachWindow(object sender, EventArgs e)
        {
            windowManager[ViewerWindowType.DetachTimetableTrainWindow].Open();
        }

        private void PressMovingTableKey(bool clockwise)
        {
            MovingTable table = FindActiveMovingTable();
            if (table != null)
                Log.HandleMovingTableInput(table, true, clockwise, TakeOverReplayForLiveInput);
            else if (!Log.ReplayOwnsInput)
                Simulator.ActiveMovingTable = null;
        }

        // Finds the Turntable or Transfertable nearest to the viewing point
        private MovingTable FindActiveMovingTable()
        {
            MovingTable activeMovingTable = null;
            float minDistanceSquared = 1000_000f;
            foreach (MovingTable movingTable in Simulator.MovingTables)
            {
                if (movingTable.WorldPosition.XNAMatrix.M44 != 100_000_000)
                {
                    float distanceSquared = (float)WorldLocation.GetDistanceSquared(movingTable.WorldPosition.WorldLocation, Camera.CameraWorldLocation);
                    if (distanceSquared <= minDistanceSquared && distanceSquared < 160_000) //must be the nearest one, but must also be near!
                    {
                        minDistanceSquared = distanceSquared;
                        activeMovingTable = movingTable;
                    }
                }
            }
            return activeMovingTable;
        }

        internal void Terminate()
        {
            World.Unload();
            SaveSettings();
            dispatcherWindow?.Close();
            dataDump.Terminate();
        }

        private int trainCount;
        private bool disposedValue;

        private void RandomSelectTrain()
        {
            try
            {
                SortedList<double, Train> users = new SortedList<double, Train>();
                foreach (var t in Simulator.Trains)
                {
                    if (t == null || t.Cars == null || t.Cars.Count == 0)
                        continue;
                    var d = WorldLocation.GetDistanceSquared(t.RearLocation, PlayerTrain.RearLocation);
                    users.Add(d + StaticRandom.NextDouble(), t);
                }
                trainCount++;
                if (trainCount >= users.Count)
                    trainCount = 0;

                ChangeSelectedTrain(users.ElementAt(trainCount).Value);

                //if (SelectedTrain.LeadLocomotive == null) SelectedTrain.LeadNextLocomotive();
                //if (SelectedTrain.LeadLocomotive != null) { PlayerLocomotive = SelectedTrain.LeadLocomotive; PlayerLocomotiveViewer = World.Trains.GetViewer(Simulator.PlayerLocomotive); }

            }
            catch
            {
                ChangeSelectedTrain(PlayerTrain);
            }
            Simulator.AI.TrainListChanged = true;
            CameraActivate();
        }

        /// <summary>
        /// The user has left-clicked with U pressed.
        /// If the mouse was over a coupler, then uncouple the car.
        /// </summary>
        private void TryUncoupleAt(Vector3 nearPoint, Vector3 farPoint)
        {
            // Create a ray from the near clip plane to the far clip plane.
            Vector3 direction = farPoint - nearPoint;
            direction.Normalize();
            Ray pickRay = new Ray(nearPoint, direction);

            // check each car
            int carNo = 0;
            TrackTraveller traveller = PlayerTrain.FrontTrackTraveller.Reverse();
            foreach (TrainCar car in PlayerTrain.Cars)
            {
                float d = (car.CouplerSlackM + car.GetCouplerZeroLengthM()) / 2;
                traveller = traveller.Move(car.CarLengthM + d);

                Vector3 xnaCenter = Camera.XnaLocation(traveller.Location);
                float radius = 2f;  // 2 meter click range
                BoundingSphere boundingSphere = new BoundingSphere(xnaCenter, radius);

                if (null != pickRay.Intersects(boundingSphere))
                {
                    UncoupleBehind(car, carNo < PlayerTrain.Cars.Count - 1 ? PlayerTrain.Cars[carNo + 1] : null);
                    break;
                }
                traveller = traveller.Move(d);
                carNo++;
            }
        }

        /// <summary>
        /// The user has left-clicked with Alt key pressed.
        /// If the mouse was over a switch, then toggle the switch.
        /// No action if toggling blocks the player loco's path.
        /// </summary>
        private void TryThrowSwitchAt(Vector3 nearPoint, Vector3 farPoint)
        {
            JunctionNode bestJunction = null;
            float bestD = 10;
            // check each switch
            foreach (JunctionNode junctionNode in RuntimeDataResolver.Instance.TrackWorld.TrackDatabase.JunctionNodes)
            {
                Vector3 xnaCenter = Camera.XnaLocation(junctionNode.Location);
                float d = xnaCenter.LineSegmentDistanceSquare(nearPoint, farPoint);

                if (bestD > d)
                {
                    bestJunction = junctionNode;
                    bestD = d;
                }
            }
            if (bestJunction != null)
                Log.ToggleSelectedJunction(bestJunction.NodeIndex, TakeOverReplayForLiveInput);
        }

        private void ToggleRelativeJunction(Direction direction) => Log.ToggleRelativeJunction(direction, TakeOverReplayForLiveInput);

        private void ToggleRelativeJunctionFromKey(Direction direction)
        {
            if (PlayerTrain?.ControlMode is TrainControlMode.Manual or TrainControlMode.Explorer)
                ToggleRelativeJunction(direction);
            else
                Simulator.Confirmer.Warning(direction == Direction.Forward ? CabControl.SwitchAhead : CabControl.SwitchBehind, CabSetting.Warn1);
        }

        internal void UncoupleBehind(TrainCar front, TrainCar rear)
        {
            if (Log.RequestUncouple(front, rear, TakeOverReplayForLiveInput))
                PresentUncouple();
        }

        private void PresentUncouple()
        {
            //make the camera train to be the player train
            if (PlayerLocomotive != null && PlayerLocomotive.Train != null)
                this.SelectedTrain = PlayerLocomotive.Train;
            CameraActivate();
        }

        internal void BeginRender(RenderFrame frame)
        {
            if (frame.IsScreenChanged)
            {
                AdjustCabHeight(DisplaySize.X, DisplaySize.Y);
            }

            MaterialManager.UpdateShaders();
        }

        internal void EndRender(RenderFrame frame)
        {
            // VisibilityState is used to delay calling SaveScreenshot() by one render cycle.
            // We want the hiding of the MessageWindow to take effect on the screen before the screen content is saved.
            if (Visibility == VisibilityState.Hidden)  // Test for Hidden state must come before setting Hidden state.
            {
                Visibility = VisibilityState.ScreenshotPending;  // Next state else this path would be taken more than once.
                if (!Directory.Exists(RuntimeInfo.ScreenshotFolder))
                    Directory.CreateDirectory(RuntimeInfo.ScreenshotFolder);
                string fileName = Path.Combine(RuntimeInfo.ScreenshotFolder, $"{Application.ProductName} {DateTime.Now:yyyy-MM-dd hh-mm-ss}.png");
                SaveScreenshotToFile(Game.GraphicsDevice, fileName, false, false);
                SaveScreenshot = false; // cancel trigger
            }
            if (SaveScreenshot)
            {
                Visibility = VisibilityState.Hidden;
                // Hide MessageWindow
                windowManager[ViewerWindowType.NotificationOverlay].Close();
                // Audible confirmation that screenshot taken
                ViewerSounds.HandleEvent(TrainEvent.TakeScreenshot);
            }

            // SaveActivityThumbnail and FileStem set by Viewer3D
            // <CJComment> Intended to save a thumbnail-sized image but can't find a way to do this.
            // Currently saving a full screen image and then showing it in Menu.exe at a thumbnail size.
            // </CJComment>
            if (SaveActivityThumbnail)
            {
                SaveActivityThumbnail = false;
                SaveScreenshotToFile(Game.GraphicsDevice, Path.Combine(RuntimeInfo.UserDataFolder, SaveActivityFileStem + ".png"), true, true);
                Simulator.Confirmer.PlainTextMessage(ConfirmLevel.Message, Catalog.GetString("Game saved"), 5);
            }
        }

        private void SaveScreenshotToFile(GraphicsDevice graphicsDevice, string fileName, bool silent, bool thumbnail)
        {
            if (graphicsDevice.GraphicsProfile != GraphicsProfile.HiDef)
                return;

            int width = graphicsDevice.PresentationParameters.BackBufferWidth;
            int heigh = graphicsDevice.PresentationParameters.BackBufferHeight;

            byte[] backBuffer = new byte[width * heigh * 4];
            graphicsDevice.GetBackBufferData(backBuffer);

            Task.Run(() =>
            {
                for (int i = 0; i < backBuffer.Length; i += 4)
                {
                    (backBuffer[i + 0], backBuffer[i + 2], backBuffer[i + 3]) = (backBuffer[i + 2], backBuffer[i + 0], 0xFF);
                }

                using (System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(width, heigh, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    System.Drawing.Imaging.BitmapData bmData = bitmap.LockBits(new System.Drawing.Rectangle(0, 0, width, heigh), System.Drawing.Imaging.ImageLockMode.ReadWrite, bitmap.PixelFormat);
                    System.Runtime.InteropServices.Marshal.Copy(backBuffer, 0, bmData.Scan0, 4 * width * heigh);
                    bitmap.UnlockBits(bmData);
                    if (thumbnail)
                    {
                        float scale = Math.Min(bitmap.Width / 640f, bitmap.Height / 480);
                        using (System.Drawing.Bitmap resize = new System.Drawing.Bitmap(bitmap, new System.Drawing.Size((int)(bitmap.Width / scale), (int)(bitmap.Height / scale))))
                            resize.Save(fileName, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    else
                    {
                        bitmap.Save(fileName, System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            });
            if (!silent)
                Simulator.Confirmer.PlainTextMessage(ConfirmLevel.Message, $"Saving screenshot to '{fileName}'.", 10);
            Visibility = VisibilityState.Visible;
            // Reveal MessageWindow
            windowManager[ViewerWindowType.NotificationOverlay].Open();
        }

        protected virtual void Dispose(bool disposing)
        {
            if (disposing && Simulator != null)
            {
                Simulator.CameraPresentationRequested -= ApplyCameraPresentation;
                Log.SetMovingTableReplayAnimator(null);
                Log.SetCabChangedNotifier(null);
                Log.SetReplayUncoupledNotifier(null);
            }
            if (!disposedValue)
            {
                if (disposing)
                {
                    dataDump?.Dispose();
                    dispatcherWindow?.Dispose();
                    actualCursor?.Dispose();
                }
                disposedValue = true;
            }
        }

        public void Dispose()
        {
            // Do not change this code. Put cleanup code in 'Dispose(bool disposing)' method
            Dispose(disposing: true);
            GC.SuppressFinalize(this);
        }

        internal void PrepareSave(string fileStem)
        {
            // Set these so RenderFrame can use them when its thread gets control.
            SaveActivityFileStem = fileStem;
            SaveActivityThumbnail = true;

        }

        public async ValueTask<ViewerSaveState> Snapshot()
        {
            ViewerSaveState viewerState = new ViewerSaveState()
            {
                PlayerTrainIndex = Simulator.Trains.IndexOf(PlayerTrain),
                PlayerLocomotiveIndex = PlayerTrain.Cars.IndexOf(PlayerLocomotive),
                SelectedTrainIndex = Simulator.Trains.IndexOf(SelectedTrain),
                SelectedCameraIndex = WellKnownCameras.IndexOf(Camera),
                CabOffset = new System.Drawing.Point(CabXOffsetPixels, CabYOffsetPixels),
                NightTexturesLoaded = !NightTexturesNotLoaded,
                DayTexturesLoaded = !DayTexturesNotLoaded,
                CabState2D = (PlayerLocomotiveViewer as MSTSLocomotiveViewer).CabRenderer is CabRenderer cabRenderer ? await cabRenderer.Snapshot().ConfigureAwait(false) : null,
                CabState3D = (PlayerLocomotiveViewer as MSTSLocomotiveViewer).CabRenderer3D is CabRenderer cabRenderer3d ? await cabRenderer3d.Snapshot().ConfigureAwait(false) : null,
                WeatherState = await World.WeatherControl.Snapshot().ConfigureAwait(false),
                CurrentCamera = await Camera.Snapshot().ConfigureAwait(false),
                ActiveFreeRoamCameraIndex = Camera is FreeRoamCamera freeRoam ? FreeRoamCameraList.IndexOf(freeRoam) : null,
                Cab3DEnabled = ThreeDimCabCamera.Enabled,
                Cab2DLetterboxed = Letterbox2DCab,
                AbovegroundCameraIndex = AbovegroundCamera != null ? WellKnownCameras.IndexOf(AbovegroundCamera) : null,
                AbovegroundFreeRoamCameraIndex = AbovegroundCamera is FreeRoamCamera abovegroundFreeRoam ? FreeRoamCameraList.IndexOf(abovegroundFreeRoam) : null,
            };
            foreach (Camera camera in WellKnownCameras)
            {
                viewerState.CameraStates.Add(await camera.Snapshot().ConfigureAwait(false));
            }
            foreach (FreeRoamCamera camera in FreeRoamCameraList)
                viewerState.FreeRoamCameraStates.Add(await camera.Snapshot().ConfigureAwait(false));
            return viewerState;
        }

        public async ValueTask Restore(ViewerSaveState saveState)
        {
            ArgumentNullException.ThrowIfNull(saveState, nameof(saveState));
            Train playerTrain = Simulator.Trains[saveState.PlayerTrainIndex];
            PlayerLocomotive = playerTrain.Cars[saveState.PlayerLocomotiveIndex] as MSTSLocomotive;

            int selected = saveState.SelectedTrainIndex;
            if (selected >= 0 && selected < Simulator.Trains.Count)
            {
                SelectedTrain = Simulator.Trains[selected];
            }
            else if (selected < 0)
            {
                SelectedTrain = Simulator.Trains[0];
            }
            if (saveState.Cab2DLetterboxed is bool letterboxed && letterboxed != Letterbox2DCab)
            {
                Letterbox2DCab = letterboxed;
                AdjustCabHeight(DisplaySize.X, DisplaySize.Y);
            }
            CabXOffsetPixels = saveState.CabOffset.X;
            CabYOffsetPixels = saveState.CabOffset.Y;
            for (int i = 0; i < WellKnownCameras.Count && i < saveState.CameraStates.Count; i++)
            {
                await WellKnownCameras[i].Restore(saveState.CameraStates[i]).ConfigureAwait(false);
            }
            FreeRoamCameraList.Clear();
            if (saveState.FreeRoamCameraStates != null)
            {
                foreach (CameraSaveState cameraState in saveState.FreeRoamCameraStates)
                {
                    FreeRoamCamera camera = new FreeRoamCamera(this, Camera);
                    await camera.Restore(cameraState).ConfigureAwait(false);
                    FreeRoamCameraList.Add(camera);
                }
            }
            if (saveState.Cab3DEnabled.HasValue)
                ThreeDimCabCamera.Enabled = saveState.Cab3DEnabled.Value;
            restoringCamera = true;
            try
            {
                if (saveState.ActiveFreeRoamCameraIndex is int index && index >= 0 && index < FreeRoamCameraList.Count)
                    FreeRoamCameraList[index].Activate();
                else if (saveState.SelectedCameraIndex == -1)
                    new FreeRoamCamera(this, Camera).Activate();
                else
                    WellKnownCameras[saveState.SelectedCameraIndex].Activate();
                Simulator.PlayerIsInCab = Camera.Style is CameraStyle.Cab or CameraStyle.Cab3D;
            }
            finally
            {
                restoringCamera = false;
            }
            await Camera.Restore(saveState.CurrentCamera).ConfigureAwait(false);

            AbovegroundCamera = saveState.AbovegroundCameraIndex is int known && known >= 0 && known < WellKnownCameras.Count
                ? WellKnownCameras[known]
                : saveState.AbovegroundFreeRoamCameraIndex is int free && free >= 0 && free < FreeRoamCameraList.Count ? FreeRoamCameraList[free] : null;

            CabXOffsetPixels = saveState.CabOffset.X;
            CabYOffsetPixels = saveState.CabOffset.Y;

            NightTexturesNotLoaded = !saveState.NightTexturesLoaded;
            DayTexturesNotLoaded = !saveState.DayTexturesLoaded;
            LoadMemoryThreshold = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes - 512;
            TryLoadingNightTextures = true;
            TryLoadingDayTextures = true;

            await World.WeatherControl.Restore(saveState.WeatherState).ConfigureAwait(false);

            if (saveState.CabState2D != null)
                await (PlayerLocomotiveViewer as MSTSLocomotiveViewer).CabRenderer.Restore(saveState.CabState2D).ConfigureAwait(false);
            if (saveState.CabState3D != null)
                await (PlayerLocomotiveViewer as MSTSLocomotiveViewer).CabRenderer3D.Restore(saveState.CabState3D).ConfigureAwait(false);
        }
    }
}
