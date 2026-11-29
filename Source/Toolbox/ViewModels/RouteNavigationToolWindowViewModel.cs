using System;
using System.Collections.Immutable;
using System.Collections.ObjectModel;

using FreeTrainSimulator.Toolbox.ToolWindows;

using GetText;

namespace FreeTrainSimulator.Toolbox.ViewModels
{
    /// <summary>
    /// Bindable view model for the hosted route-navigation dockable tool window. Pulls an immutable
    /// <see cref="RouteNavigationSnapshot"/> from the <see cref="RouteNavigationToolWindow"/> bridge on the
    /// shared <see cref="ToolWindowRefreshScheduler"/> and exposes filterable station, platform, and siding
    /// lists (selecting a row centers and highlights the map) plus by-id track item and track node searches.
    /// All navigation is forwarded back to the bridge, which marshals it onto the game thread.
    /// </summary>
    internal sealed class RouteNavigationToolWindowViewModel : PollingToolWindowViewModel
    {
        private readonly RouteNavigationToolWindow toolWindow;
        private string stationFilter = string.Empty;
        private string platformFilter = string.Empty;
        private string sidingFilter = string.Empty;
        private string trackItemSearchText = string.Empty;
        private string trackNodeSearchText = string.Empty;
        private bool searchRoads;
        private bool searchItemRoads;
        private RouteNavigationItemViewModel selectedStation;
        private RouteNavigationItemViewModel selectedPlatform;
        private RouteNavigationItemViewModel selectedSiding;
        private bool suppressSelectionCommand;
        private int selectedTabIndex;
        private string propertyLabel = CatalogManager.Catalog.GetString("Property");
        private string valueLabel = CatalogManager.Catalog.GetString("Value");
        private RouteNavigationSnapshot displayed = RouteNavigationSnapshot.Empty;
        private ImmutableArray<ToolWindowRow> displayedRows = ImmutableArray<ToolWindowRow>.Empty;

        public RouteNavigationToolWindowViewModel(RouteNavigationToolWindow toolWindow, ToolWindowRefreshScheduler scheduler)
            : base(scheduler, ToolWindowRefreshScheduler.BaseInterval)
        {
            ArgumentNullException.ThrowIfNull(toolWindow);

            this.toolWindow = toolWindow;
            TrackItemSearchCommand = new RelayCommand(_ => toolWindow.SearchTrackItemByIndex(TrackItemSearchText, SearchItemRoads, displayed.RouteIdentity));
            TrackNodeSearchCommand = new RelayCommand(_ => toolWindow.SearchTrackNodeByIndex(TrackNodeSearchText, SearchRoads, displayed.RouteIdentity));
        }

        public string Title => toolWindow.Title;

        public ObservableCollection<RouteNavigationItemViewModel> Stations { get; } = new ObservableCollection<RouteNavigationItemViewModel>();

        public ObservableCollection<RouteNavigationItemViewModel> Platforms { get; } = new ObservableCollection<RouteNavigationItemViewModel>();

        public ObservableCollection<RouteNavigationItemViewModel> Sidings { get; } = new ObservableCollection<RouteNavigationItemViewModel>();

        /// <summary>Detail rows for the active tab's last successful result.</summary>
        public ObservableCollection<DebugToolWindowRowViewModel> DetailRows { get; } = new ObservableCollection<DebugToolWindowRowViewModel>();

        public bool HasResult => !displayedRows.IsDefaultOrEmpty;

        public string SelectedResultLabel => (RouteNavigationToolWindow.Tab)SelectedTabIndex switch
        {
            RouteNavigationToolWindow.Tab.Stations => CatalogManager.Catalog.GetString("Selected Station"),
            RouteNavigationToolWindow.Tab.Platforms => CatalogManager.Catalog.GetString("Selected Platform"),
            RouteNavigationToolWindow.Tab.Sidings => CatalogManager.Catalog.GetString("Selected Siding"),
            RouteNavigationToolWindow.Tab.TrackItem => CatalogManager.Catalog.GetString("Selected Track Item"),
            RouteNavigationToolWindow.Tab.TrackNode => CatalogManager.Catalog.GetString("Selected Track Node"),
            _ => string.Empty,
        };

        public string PropertyLabel => propertyLabel;
        public string ValueLabel => valueLabel;

        public int SelectedTabIndex
        {
            get => selectedTabIndex;
            set
            {
                if (SetProperty(ref selectedTabIndex, value))
                {
                    OnPropertyChanged(nameof(SelectedResultLabel));
                    Refresh();
                }
            }
        }

        internal void RefreshLocalization()
        {
            OnPropertyChanged(nameof(SelectedResultLabel));
            OnPropertyChanged(nameof(PropertyLabel));
            OnPropertyChanged(nameof(ValueLabel));
        }

        public RelayCommand TrackItemSearchCommand { get; }

        public RelayCommand TrackNodeSearchCommand { get; }

        public string StationFilter
        {
            get => stationFilter;
            set
            {
                if (SetProperty(ref stationFilter, value))
                    ApplyFilter(Stations, value);
            }
        }

        public string PlatformFilter
        {
            get => platformFilter;
            set
            {
                if (SetProperty(ref platformFilter, value))
                    ApplyFilter(Platforms, value);
            }
        }

        public string SidingFilter
        {
            get => sidingFilter;
            set
            {
                if (SetProperty(ref sidingFilter, value))
                    ApplyFilter(Sidings, value);
            }
        }

        public string TrackItemSearchText
        {
            get => trackItemSearchText;
            set => SetProperty(ref trackItemSearchText, value);
        }

        public string TrackNodeSearchText
        {
            get => trackNodeSearchText;
            set => SetProperty(ref trackNodeSearchText, value);
        }

        /// <summary>When true the track node search targets road nodes; otherwise rail nodes.</summary>
        public bool SearchRoads
        {
            get => searchRoads;
            set => SetProperty(ref searchRoads, value);
        }

        /// <summary>When true the track item search targets road items independently of the node search.</summary>
        public bool SearchItemRoads
        {
            get => searchItemRoads;
            set => SetProperty(ref searchItemRoads, value);
        }

        public RouteNavigationItemViewModel SelectedStation
        {
            get => selectedStation;
            private set => SetProperty(ref selectedStation, value);
        }

        public RouteNavigationItemViewModel SelectedPlatform
        {
            get => selectedPlatform;
            private set => SetProperty(ref selectedPlatform, value);
        }

        public RouteNavigationItemViewModel SelectedSiding
        {
            get => selectedSiding;
            private set => SetProperty(ref selectedSiding, value);
        }

        /// <summary>
        /// Handles a user-initiated station pick from the view's SelectionChanged handler. See
        /// <see cref="Views.ToolWindowSelection"/> for why selection is delivered this way rather than through a
        /// TwoWay binding.
        /// </summary>
        public void UserSelectStation(RouteNavigationItemViewModel station)
        {
            if (station == null || suppressSelectionCommand)
                return;

            SelectedStation = station;
            toolWindow.NavigateToStation(station.Index, displayed.RouteIdentity);
        }

        /// <summary>Handles a user-initiated platform pick; see <see cref="UserSelectStation"/>.</summary>
        public void UserSelectPlatform(RouteNavigationItemViewModel platform)
        {
            if (platform == null || suppressSelectionCommand)
                return;

            SelectedPlatform = platform;
            toolWindow.NavigateToPlatform(platform.Index, displayed.RouteIdentity);
        }

        /// <summary>Handles a user-initiated siding pick; see <see cref="UserSelectStation"/>.</summary>
        public void UserSelectSiding(RouteNavigationItemViewModel siding)
        {
            if (siding == null || suppressSelectionCommand)
                return;

            SelectedSiding = siding;
            toolWindow.NavigateToSiding(siding.Index, displayed.RouteIdentity);
        }

        protected override void OnStarted() => toolWindow.Active = true;

        protected override void OnStopped() => toolWindow.Active = false;

        protected override void Refresh()
        {
            RouteNavigationSnapshot snapshot = toolWindow.CaptureRouteNavigationSnapshot();
            if (!ReferenceEquals(snapshot, displayed))
            {
                if (!ReferenceEquals(snapshot.RouteIdentity, displayed.RouteIdentity))
                {
                    SelectedStation = null;
                    SelectedPlatform = null;
                    SelectedSiding = null;
                }

                if (snapshot.Stations != displayed.Stations)
                    Sync(Stations, snapshot.Stations, stationFilter);
                if (snapshot.Platforms != displayed.Platforms)
                    Sync(Platforms, snapshot.Platforms, platformFilter);
                if (snapshot.Sidings != displayed.Sidings)
                    Sync(Sidings, snapshot.Sidings, sidingFilter);
                displayed = snapshot;
            }

            if (!snapshot.Results.TryGetValue((RouteNavigationToolWindow.Tab)SelectedTabIndex, out ImmutableArray<ToolWindowRow> rows))
                rows = ImmutableArray<ToolWindowRow>.Empty;
            if (rows != displayedRows)
            {
                bool hadResult = HasResult;
                displayedRows = rows;
                DebugToolWindowRowViewModel.Sync(DetailRows, rows);
                if (HasResult != hadResult)
                    OnPropertyChanged(nameof(HasResult));
            }
        }

        private void Sync(ObservableCollection<RouteNavigationItemViewModel> target, ImmutableArray<RouteNavigationRow> rows, string filter)
        {
            int selectedIndex = SelectedIndexOf(target);

            for (int i = 0; i < rows.Length; i++)
            {
                RouteNavigationRow row = rows[i];
                if (i < target.Count)
                    target[i].Update(row.Index, row.Name, row.GroupName);
                else
                    target.Add(new RouteNavigationItemViewModel(row.Index, row.Name, row.GroupName));
            }

            for (int i = target.Count - 1; i >= rows.Length; i--)
                target.RemoveAt(i);

            ApplyFilter(target, filter);

            if (selectedIndex >= 0)
                RestoreSelection(target, selectedIndex);
        }

        private int SelectedIndexOf(ObservableCollection<RouteNavigationItemViewModel> target)
        {
            return ReferenceEquals(target, Stations)
                ? SelectedStation?.Index ?? -1
                : ReferenceEquals(target, Platforms) ? SelectedPlatform?.Index ?? -1 : SelectedSiding?.Index ?? -1;
        }

        private void RestoreSelection(ObservableCollection<RouteNavigationItemViewModel> target, int index)
        {
            suppressSelectionCommand = true;
            try
            {
                RouteNavigationItemViewModel match = null;
                foreach (RouteNavigationItemViewModel item in target)
                {
                    if (item.Index == index)
                    {
                        match = item;
                        break;
                    }
                }

                if (ReferenceEquals(target, Stations))
                    SelectedStation = match;
                else if (ReferenceEquals(target, Platforms))
                    SelectedPlatform = match;
                else
                    SelectedSiding = match;
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private static void ApplyFilter(ObservableCollection<RouteNavigationItemViewModel> target, string filter)
        {
            foreach (RouteNavigationItemViewModel item in target)
                item.Visible = string.IsNullOrEmpty(filter)
                    || (item.Name?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false)
                    || (item.GroupName?.Contains(filter, StringComparison.OrdinalIgnoreCase) ?? false);
        }
    }

    /// <summary>Bindable row for a route-navigation name list. Observable so it can be updated in place.</summary>
    internal sealed class RouteNavigationItemViewModel : ObservableObject
    {
        private int index;
        private string name;
        private string groupName;

        public RouteNavigationItemViewModel(int index, string name, string groupName)
        {
            this.index = index;
            this.name = name;
            this.groupName = groupName;
        }

        public int Index
        {
            get => index;
            private set => SetProperty(ref index, value);
        }

        public string Name
        {
            get => name;
            private set => SetProperty(ref name, value);
        }

        public string GroupName
        {
            get => groupName;
            private set => SetProperty(ref groupName, value);
        }

        public bool Visible
        {
            get;
            set => SetProperty(ref field, value);
        } = true;

        internal void Update(int index, string name, string groupName)
        {
            Index = index;
            Name = name;
            GroupName = groupName;
        }
    }
}
