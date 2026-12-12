namespace FreeTrainSimulator.Toolbox.ViewModels
{
    /// <summary>
    /// Root view model for the WPF shell. Holds the hosted menu and dockable tool-window view models plus
    /// shell-level commands.
    /// </summary>
    internal sealed class MainWindowViewModel : ObservableObject
    {
        private ToolboxMenuViewModel menu;
        private DebugToolWindowViewModel debugTool;
        private LogToolWindowViewModel logTool;
        private RouteNavigationToolWindowViewModel routeNavigationTool;
        private MapInspectorToolWindowViewModel mapInspectorTool;
        private HelpToolWindowViewModel helpTool;
        private SettingsToolWindowViewModel settingsTool;
        private TrainPathToolWindowViewModel trainPathTool;
        private PathChartToolWindowViewModel pathChartTool;
        private StatusBarViewModel statusBar;
        private RelayCommand toggleDebugToolCommand;
        private RelayCommand toggleLogToolCommand;
        private RelayCommand toggleRouteNavigationToolCommand;
        private RelayCommand toggleMapInspectorToolCommand;
        private RelayCommand toggleHelpToolCommand;
        private RelayCommand toggleSettingsToolCommand;
        private RelayCommand toggleTrainPathToolCommand;
        private RelayCommand toggleRouteToolCommand;
        private RelayCommand showRouteToolCommand;
        private RelayCommand resetSettingsCommand;
        private RelayCommand togglePathChartToolCommand;
        private RelayCommand showPathChartToolCommand;
        private bool isDebugToolVisible;
        private bool isLogToolVisible;
        private bool isRouteNavigationToolVisible;
        private bool isMapInspectorToolVisible;
        private bool isHelpToolVisible;
        private bool isSettingsToolVisible;
        private bool isTrainPathToolVisible;
        private bool isRouteToolVisible;
        private bool isPathChartToolVisible;
        private string workspaceStatus;
        private RouteBrowserViewModel routeBrowser;

        public IRouteBrowser RouteBrowser => menu is not null ? menu : routeBrowser;

        internal void SetRouteBrowser(RouteBrowserViewModel browser)
        {
            routeBrowser = browser;
            OnPropertyChanged(nameof(RouteBrowser));
        }

        public string WorkspaceStatus
        {
            get => workspaceStatus;
            set => SetProperty(ref workspaceStatus, value);
        }

        public RelayCommand ExitCommand { get; set; }

        public RelayCommand ShowAboutCommand { get; set; }

        public ToolboxMenuViewModel Menu
        {
            get => menu;
            set
            {
                if (SetProperty(ref menu, value))
                    OnPropertyChanged(nameof(RouteBrowser));
            }
        }

        public DebugToolWindowViewModel DebugTool
        {
            get => debugTool;
            set => SetProperty(ref debugTool, value);
        }

        public LogToolWindowViewModel LogTool
        {
            get => logTool;
            set => SetProperty(ref logTool, value);
        }

        public RouteNavigationToolWindowViewModel RouteNavigationTool
        {
            get => routeNavigationTool;
            set => SetProperty(ref routeNavigationTool, value);
        }

        public MapInspectorToolWindowViewModel MapInspectorTool
        {
            get => mapInspectorTool;
            set => SetProperty(ref mapInspectorTool, value);
        }

        public HelpToolWindowViewModel HelpTool
        {
            get => helpTool;
            set => SetProperty(ref helpTool, value);
        }

        public SettingsToolWindowViewModel SettingsTool
        {
            get => settingsTool;
            set => SetProperty(ref settingsTool, value);
        }

        public TrainPathToolWindowViewModel TrainPathTool
        {
            get => trainPathTool;
            set => SetProperty(ref trainPathTool, value);
        }

        public StatusBarViewModel StatusBar
        {
            get => statusBar;
            set => SetProperty(ref statusBar, value);
        }

        public PathChartToolWindowViewModel PathChartTool
        {
            get => pathChartTool;
            set => SetProperty(ref pathChartTool, value);
        }

        public RelayCommand TogglePathChartToolCommand
        {
            get => togglePathChartToolCommand;
            set => SetProperty(ref togglePathChartToolCommand, value);
        }

        public RelayCommand ShowPathChartToolCommand
        {
            get => showPathChartToolCommand;
            set => SetProperty(ref showPathChartToolCommand, value);
        }

        public bool IsPathChartToolVisible
        {
            get => isPathChartToolVisible;
            set => SetProperty(ref isPathChartToolVisible, value);
        }

        public RelayCommand ToggleDebugToolCommand
        {
            get => toggleDebugToolCommand;
            set => SetProperty(ref toggleDebugToolCommand, value);
        }

        public RelayCommand ToggleLogToolCommand
        {
            get => toggleLogToolCommand;
            set => SetProperty(ref toggleLogToolCommand, value);
        }

        public RelayCommand ToggleRouteNavigationToolCommand
        {
            get => toggleRouteNavigationToolCommand;
            set => SetProperty(ref toggleRouteNavigationToolCommand, value);
        }

        public RelayCommand ToggleMapInspectorToolCommand
        {
            get => toggleMapInspectorToolCommand;
            set => SetProperty(ref toggleMapInspectorToolCommand, value);
        }

        public RelayCommand ToggleHelpToolCommand
        {
            get => toggleHelpToolCommand;
            set => SetProperty(ref toggleHelpToolCommand, value);
        }

        public RelayCommand ToggleSettingsToolCommand
        {
            get => toggleSettingsToolCommand;
            set => SetProperty(ref toggleSettingsToolCommand, value);
        }

        public RelayCommand ToggleTrainPathToolCommand
        {
            get => toggleTrainPathToolCommand;
            set => SetProperty(ref toggleTrainPathToolCommand, value);
        }

        public RelayCommand ToggleRouteToolCommand
        {
            get => toggleRouteToolCommand;
            set => SetProperty(ref toggleRouteToolCommand, value);
        }

        public RelayCommand ShowRouteToolCommand
        {
            get => showRouteToolCommand;
            set => SetProperty(ref showRouteToolCommand, value);
        }

        public RelayCommand ResetSettingsCommand
        {
            get => resetSettingsCommand;
            set => SetProperty(ref resetSettingsCommand, value);
        }

        public bool IsDebugToolVisible
        {
            get => isDebugToolVisible;
            set => SetProperty(ref isDebugToolVisible, value);
        }

        public bool IsLogToolVisible
        {
            get => isLogToolVisible;
            set => SetProperty(ref isLogToolVisible, value);
        }

        public bool IsRouteNavigationToolVisible
        {
            get => isRouteNavigationToolVisible;
            set => SetProperty(ref isRouteNavigationToolVisible, value);
        }

        public bool IsMapInspectorToolVisible
        {
            get => isMapInspectorToolVisible;
            set => SetProperty(ref isMapInspectorToolVisible, value);
        }

        public bool IsHelpToolVisible
        {
            get => isHelpToolVisible;
            set => SetProperty(ref isHelpToolVisible, value);
        }

        public bool IsSettingsToolVisible
        {
            get => isSettingsToolVisible;
            set => SetProperty(ref isSettingsToolVisible, value);
        }

        public bool IsTrainPathToolVisible
        {
            get => isTrainPathToolVisible;
            set => SetProperty(ref isTrainPathToolVisible, value);
        }

        public bool IsRouteToolVisible
        {
            get => isRouteToolVisible;
            set => SetProperty(ref isRouteToolVisible, value);
        }
    }
}
