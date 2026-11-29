using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows.Input;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Graphics;
using FreeTrainSimulator.Graphics.Xna;
using FreeTrainSimulator.Toolbox.ToolWindows;

using GetText;

namespace FreeTrainSimulator.Toolbox.ViewModels
{
    /// <summary>
    /// Bindable view model for the hosted settings dockable tool window. Unlike the read-only snapshot tool
    /// windows this is interactive/two-way. The bound properties use optimistic local backing fields so the
    /// checkbox reflects the user's choice immediately; the actual write to the hosted
    /// <see cref="SettingsToolWindow"/> bridge is marshaled to the game thread and applied asynchronously.
    /// Reading the bridge synchronously right after a write would return the stale (not-yet-applied) value and
    /// make WPF revert the checkbox, which is why a local field is used instead of reading the bridge live.
    /// </summary>
    internal sealed class SettingsToolWindowViewModel : ObservableObject, IToolWindowLifecycle, IDisposable
    {
        // Visibility groups and labels mirror the pre-migration WinForms menu structure.
        private static readonly (string Label, MapContentType Setting)[] trackVisibilityItems =
        {
            ("Track Segments", MapContentType.Tracks),
            ("End Nodes", MapContentType.EndNodes),
            ("Junction Nodes", MapContentType.JunctionNodes),
            ("Crossover Nodes", MapContentType.Crossovers),
            ("Level Crossings", MapContentType.LevelCrossings),
        };

        private static readonly (string Label, MapContentType Setting)[] roadVisibilityItems =
        {
            ("Road Segments", MapContentType.Roads),
            ("Road End Nodes", MapContentType.RoadEndNodes),
            ("Level Crossings", MapContentType.RoadCrossings),
            ("Car Spawners", MapContentType.CarSpawners),
        };

        private static readonly (string Label, MapContentType Setting)[] interactiveVisibilityItems =
        {
            ("Main Signals", MapContentType.Signals),
            ("Other Signals", MapContentType.OtherSignals),
            ("Platforms", MapContentType.Platforms),
            ("Platform Names", MapContentType.PlatformNames),
            ("Station Names", MapContentType.StationNames),
            ("Sidings", MapContentType.Sidings),
            ("Siding Names", MapContentType.SidingNames),
            ("Speed Limits", MapContentType.SpeedPosts),
            ("Mileposts", MapContentType.MilePosts),
            ("Hazards", MapContentType.Hazards),
            ("Pickup Points (Fuel, Cargo)", MapContentType.Pickups),
            ("Sound Regions", MapContentType.SoundRegions),
        };

        private static readonly (string Label, MapContentType Setting)[] otherVisibilityItems =
        {
            ("Tile Grid", MapContentType.Grid),
            ("Show Path", MapContentType.Paths),
        };

        // Color settings and labels mirror the subset that had color pickers in the pre-migration menu.
        private static readonly (string Label, ColorSetting Setting)[] colorItems =
        {
            ("Background Color", ColorSetting.Background),
            ("Track Color", ColorSetting.RailTrack),
            ("Track End Node Color", ColorSetting.RailTrackEnd),
            ("Track Junction Node Color", ColorSetting.RailTrackJunction),
            ("Track Crossing Color", ColorSetting.RailTrackCrossing),
            ("Track Level Crossing Color", ColorSetting.RailLevelCrossing),
            ("Road Color", ColorSetting.RoadTrack),
            ("Road End Node Color", ColorSetting.RoadTrackEnd),
            ("Path Color", ColorSetting.PathTrack),
            ("Station Color", ColorSetting.StationItem),
            ("Platform Color", ColorSetting.PlatformItem),
            ("Siding Color", ColorSetting.SidingItem),
            ("SpeedPost Color", ColorSetting.SpeedPostItem),
            ("Mile Post Color", ColorSetting.MilePostItem),
        };

        private readonly SettingsToolWindow toolWindow;
        private bool enableLogging;
        private bool restoreLastView;
        private bool fontOutline;
        private bool realTrackWidth;
        private LanguageOption selectedLanguage;
        private ICommand resetCommand;
        private string reopenLastRouteLabel;
        private string reopenLastRouteTooltip;
        private string profilesLabel;
        private string activeProfileRowLabel;
        private string newProfileNameLabel;
        private string saveProfileNameLabel;
        private string cancelProfileNameLabel;
        private string createProfileLabel;
        private string duplicateProfileLabel;
        private string deleteProfileLabel;
        private bool isEditable = true;
        private bool disposed;

        public SettingsToolWindowViewModel(SettingsToolWindow toolWindow)
        {
            ArgumentNullException.ThrowIfNull(toolWindow);
            this.toolWindow = toolWindow;

            enableLogging = toolWindow.EnableLogging;
            restoreLastView = toolWindow.RestoreLastView;
            fontOutline = toolWindow.FontOutline;
            realTrackWidth = toolWindow.RealTrackWidth;

            AvailableLanguages = toolWindow.AvailableLanguages;
            selectedLanguage = FindLanguage(toolWindow.Language);

            TrackVisibilityGroup = new VisibilityGroupViewModel(CreateVisibilityItems(trackVisibilityItems), toolWindow.SetGroupVisibility);
            RoadVisibilityGroup = new VisibilityGroupViewModel(CreateVisibilityItems(roadVisibilityItems), toolWindow.SetGroupVisibility);
            InteractiveVisibilityGroup = new VisibilityGroupViewModel(CreateVisibilityItems(interactiveVisibilityItems), toolWindow.SetGroupVisibility);
            OtherVisibilityItems = CreateVisibilityItems(otherVisibilityItems);
            ColorItems = CreateColorItems();
            UpdateLocalizedLabels();
        }

        public string Title => toolWindow.Title;

        public string ProfileName { get; init; }

        public ManageProfilesViewModel ProfileManagement { get; init; }

        public string ActiveProfileText => string.IsNullOrEmpty(ProfileName) ? string.Empty : CatalogManager.Catalog.GetString("Active profile: {0}", ProfileName);

        public string ReopenLastRouteLabel => reopenLastRouteLabel;

        public string ReopenLastRouteTooltip => reopenLastRouteTooltip;

        public string ProfilesLabel => profilesLabel;

        public string ActiveProfileRowLabel => activeProfileRowLabel;

        public string NewProfileNameLabel => newProfileNameLabel;

        public string SaveProfileNameLabel => saveProfileNameLabel;

        public string CancelProfileNameLabel => cancelProfileNameLabel;

        public string CreateProfileLabel => createProfileLabel;

        public string DuplicateProfileLabel => duplicateProfileLabel;

        public string DeleteProfileLabel => deleteProfileLabel;

        internal void RefreshLocalization()
        {
            UpdateLocalizedLabels();
            OnPropertyChanged(nameof(ActiveProfileText));
        }

        private void UpdateLocalizedLabels()
        {
            Catalog catalog = CatalogManager.Catalog;
            string visibilityHint = catalog.GetString("Show or hide all items in this group");
            TrackVisibilityGroup.RefreshLocalization(catalog.GetString("Track Items"), visibilityHint);
            RoadVisibilityGroup.RefreshLocalization(catalog.GetString("Road Items"), visibilityHint);
            InteractiveVisibilityGroup.RefreshLocalization(catalog.GetString("Interactives"), visibilityHint);
            SetProperty(ref reopenLastRouteLabel, catalog.GetString("Reopen last route on startup"), nameof(ReopenLastRouteLabel));
            SetProperty(ref reopenLastRouteTooltip, catalog.GetString("Reopens the last route and restores its saved path and map view."), nameof(ReopenLastRouteTooltip));
            SetProperty(ref profilesLabel, catalog.GetString("Profiles"), nameof(ProfilesLabel));
            SetProperty(ref activeProfileRowLabel, catalog.GetString("Active"), nameof(ActiveProfileRowLabel));
            SetProperty(ref newProfileNameLabel, catalog.GetString("New profile name"), nameof(NewProfileNameLabel));
            SetProperty(ref saveProfileNameLabel, catalog.GetString("Save"), nameof(SaveProfileNameLabel));
            SetProperty(ref cancelProfileNameLabel, catalog.GetString("Cancel"), nameof(CancelProfileNameLabel));
            SetProperty(ref createProfileLabel, catalog.GetString("Create Profile"), nameof(CreateProfileLabel));
            SetProperty(ref duplicateProfileLabel, catalog.GetString("Duplicate Profile"), nameof(DuplicateProfileLabel));
            SetProperty(ref deleteProfileLabel, catalog.GetString("Delete Profile"), nameof(DeleteProfileLabel));
        }

        public bool IsEditable
        {
            get => isEditable;
            set => SetProperty(ref isEditable, value);
        }

        /// <summary>
        /// Command invoked by the Settings view's "Reset to Defaults" button. The shell owns the reset flow
        /// (confirmation prompt, dock-layout reset, persistence) and assigns it here, so the button works
        /// whether the Settings pane is docked or floating in its own window.
        /// </summary>
        public ICommand ResetCommand
        {
            get => resetCommand;
            set => SetProperty(ref resetCommand, value);
        }

        /// <summary>UI languages available for selection (system default plus installed locales).</summary>
        public ImmutableArray<LanguageOption> AvailableLanguages { get; }

        public VisibilityGroupViewModel TrackVisibilityGroup { get; }

        public VisibilityGroupViewModel RoadVisibilityGroup { get; }

        public VisibilityGroupViewModel InteractiveVisibilityGroup { get; }

        public ReadOnlyCollection<VisibilityItemViewModel> OtherVisibilityItems { get; }

        public ReadOnlyCollection<ColorItemViewModel> ColorItems { get; }

        public bool EnableLogging
        {
            get => enableLogging;
            set
            {
                if (SetProperty(ref enableLogging, value))
                    toolWindow.SetEnableLogging(value);
            }
        }

        public bool RestoreLastView
        {
            get => restoreLastView;
            set
            {
                if (SetProperty(ref restoreLastView, value))
                    toolWindow.SetRestoreLastView(value);
            }
        }

        public bool FontOutline
        {
            get => fontOutline;
            set
            {
                if (SetProperty(ref fontOutline, value))
                    toolWindow.SetFontOutline(value);
            }
        }

        public bool RealTrackWidth
        {
            get => realTrackWidth;
            set
            {
                if (SetProperty(ref realTrackWidth, value))
                    toolWindow.SetRealTrackWidth(value);
            }
        }

        /// <summary>
        /// Currently selected UI language. Bound one-way (source to target) only; user picks are delivered
        /// through <see cref="UserSelectLanguage"/> from the view's SelectionChanged handler. See
        /// <see cref="Views.ToolWindowSelection"/> for why a TwoWay binding is unreliable in these hosted tool
        /// windows.
        /// </summary>
        public LanguageOption SelectedLanguage
        {
            get => selectedLanguage;
            private set => SetProperty(ref selectedLanguage, value);
        }

        /// <summary>
        /// Handles a user-initiated language pick from the view's SelectionChanged handler. Forwards the chosen
        /// culture code to the bridge, which reloads the gettext catalog and (in hosted mode) drives the WPF
        /// shell's re-localization.
        /// </summary>
        public void UserSelectLanguage(LanguageOption language)
        {
            if (language == null || EqualityComparer<LanguageOption>.Default.Equals(selectedLanguage, language))
                return;

            SelectedLanguage = language;
            toolWindow.SetLanguage(language.Code);
        }

        public void Start()
        {
            ObjectDisposedException.ThrowIf(disposed, nameof(SettingsToolWindowViewModel));

            // Re-sync the local fields from the bridge in case settings changed elsewhere while the pane was
            // hidden, so the checkboxes reflect the live state when shown. SetProperty only raises a change
            // notification when the value actually differs.
            SetProperty(ref enableLogging, toolWindow.EnableLogging, nameof(EnableLogging));
            RefreshAppearanceFromBridge();
        }

        public void Stop()
        {
            _ = this;
        }

        /// <summary>
        /// Resets the appearance preferences (colors, item visibility, font outline, real track width, and
        /// restore-last-view) to their defaults through the bridge and re-syncs every bound field so the UI
        /// reflects the new state. The logging preference is intentionally left unchanged.
        /// </summary>
        public async Task ResetToDefaultsAsync()
        {
            ObjectDisposedException.ThrowIf(disposed, nameof(SettingsToolWindowViewModel));

            await toolWindow.ResetToDefaultsAsync().ConfigureAwait(true);
            RefreshAppearanceFromBridge();
        }

        public void Dispose()
        {
            disposed = true;
        }

        // Re-syncs the appearance-related bound fields and item collections from the bridge. Logging is
        // excluded so it can be refreshed separately (and so reset can skip it).
        private void RefreshAppearanceFromBridge()
        {
            SetProperty(ref restoreLastView, toolWindow.RestoreLastView, nameof(RestoreLastView));
            SetProperty(ref fontOutline, toolWindow.FontOutline, nameof(FontOutline));
            SetProperty(ref realTrackWidth, toolWindow.RealTrackWidth, nameof(RealTrackWidth));
            SetProperty(ref selectedLanguage, FindLanguage(toolWindow.Language), nameof(SelectedLanguage));

            RefreshVisibilityItems(TrackVisibilityGroup.Items);
            RefreshVisibilityItems(RoadVisibilityGroup.Items);
            RefreshVisibilityItems(InteractiveVisibilityGroup.Items);
            RefreshVisibilityItems(OtherVisibilityItems);
            foreach (ColorItemViewModel item in ColorItems)
                item.Refresh(toolWindow.GetColorPreference(item.Setting));
        }

        private ReadOnlyCollection<VisibilityItemViewModel> CreateVisibilityItems((string Label, MapContentType Setting)[] source)
        {
            List<VisibilityItemViewModel> items = new List<VisibilityItemViewModel>(source.Length);
            foreach ((string label, MapContentType setting) in source)
                items.Add(new VisibilityItemViewModel(label, setting, toolWindow.GetItemVisibility(setting), toolWindow.SetItemVisibility));
            return items.AsReadOnly();
        }

        private ReadOnlyCollection<ColorItemViewModel> CreateColorItems()
        {
            List<ColorItemViewModel> items = new List<ColorItemViewModel>(colorItems.Length);
            foreach ((string label, ColorSetting setting) in colorItems)
                items.Add(new ColorItemViewModel(label, setting, toolWindow.GetColorPreference(setting), ColorExtension.SortedColorNames, toolWindow.SetColorPreference));
            return items.AsReadOnly();
        }

        private void RefreshVisibilityItems(ReadOnlyCollection<VisibilityItemViewModel> items)
        {
            foreach (VisibilityItemViewModel item in items)
                item.Refresh(toolWindow.GetItemVisibility(item.Setting));
        }

        // Resolves the persisted language code to its matching option (falling back to the system default) so
        // the picker shows the active language by reference equality with an item in AvailableLanguages.
        private LanguageOption FindLanguage(string code)
        {
            foreach (LanguageOption option in AvailableLanguages)
            {
                if (string.Equals(option.Code, code, StringComparison.OrdinalIgnoreCase))
                    return option;
            }

            return AvailableLanguages.IsDefaultOrEmpty ? null : AvailableLanguages[0];
        }
    }
}