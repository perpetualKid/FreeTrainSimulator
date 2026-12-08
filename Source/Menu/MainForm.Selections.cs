using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

namespace FreeTrainSimulator.Menu
{
    public partial class MainForm
    {
        private static readonly WagonReferenceModel anyConsist = ImmutableArray<WagonSetModel>.Empty.Any();

        private async Task ProfileChanged(ProfileModel profileModel)
        {
            if (profileModel != null && SelectedProfile == profileModel)
                return;

            await InvokeAsync(() => { buttonOptions.Enabled = buttonResume.Enabled = false; }).ConfigureAwait(false);
            ctsProfileLoading = await ctsProfileLoading.ResetCancellationTokenSource(semaphoreSlim, true).ConfigureAwait(false);

            Task<ContentModel> contentModelTask = ContentModel.Get(ctsProfileLoading.Token);
            SelectedProfile = profileModel;
            Task<ProfileUserSettingsModel> profileUserSettingsTask = SelectedProfile.LoadSettingsModel<ProfileUserSettingsModel>(ctsProfileLoading.Token);
            UpdateProfilesDropdown(profileModel);
            Task<ProfileSelectionsModel> profileSelectionsTask = SelectedProfile.LoadSettingsModel<ProfileSelectionsModel>(ctsProfileLoading.Token);

            ProfileUserSettings = await profileUserSettingsTask.ConfigureAwait(false);

            if (ProfileUserSettings.LogLevel != TraceEventType.Critical)
            {
                string logFileName = RuntimeInfo.LogFile(ProfileUserSettings.LogFilePath, ProfileUserSettings.LogFileName);
                LoggingUtil.InitLogging(logFileName, ProfileUserSettings.LogLevel, false, false);
                ProfileUserSettings.Log();
            }

            LoadLanguage();
            LoadOptions();
            Task updateTask = CheckForUpdateAsync();

            //Initial setup if necessary
            ContentModel = await contentModelTask.ConfigureAwait(false);
            ProfileSelections = await profileSelectionsTask.ConfigureAwait(false);
            if (ContentModel.ContentFolders.Length == 0 || ContentModel.RefreshRequired())
            {
                await ShowOptionsForm(true).ConfigureAwait(false);
            }
            else
            {
                SetupFoldersDropdown(ContentModel.ContentFolders);
                await SetupFolderFromSelection().ConfigureAwait(false);
            }

            await updateTask.ConfigureAwait(false);
            await InvokeAsync(() => { buttonOptions.Enabled = buttonResume.Enabled = true; }).ConfigureAwait(false);
        }

        private async Task FolderChanged(FolderModel contentFolder)
        {
            if (contentFolder.Name == ProfileSelections.FolderName)
                return;

            contentFolder = comboBoxFolder.SetComboBoxItem((FolderModel folderItem) => string.Equals(folderItem.Name, contentFolder?.Name, StringComparison.OrdinalIgnoreCase));
            ProfileSelections.FolderName = contentFolder?.Name;

            await SetupFolderFromSelection().ConfigureAwait(false);
        }

        private async ValueTask RouteChanged(RouteModelHeader routeModel)
        {
            if (routeModel?.Id == ProfileSelections.RouteId)
                return;

            routeModel = comboBoxRoute.SetComboBoxItem((RouteModelHeader routeModelItem) => string.Equals(routeModelItem.Name, routeModel?.Name, StringComparison.OrdinalIgnoreCase));

            ProfileSelections.RouteId = routeModel?.Id;
            await SetupRouteFromSelection().ConfigureAwait(false);
        }

        private void ActivityChanged(ActivityModelHeader activityModel)
        {
            if (activityModel?.Id == ProfileSelections.ActivityId)
                return;

            activityModel = comboBoxActivity.SetComboBoxItem((ActivityModelHeader activityItem) => string.Equals(activityItem.Id, activityModel?.Id, StringComparison.OrdinalIgnoreCase));

            ProfileSelections.ActivityId = activityModel?.Id;
            ProfileSelections.ActivityType = activityModel.ActivityType;
            ProfileSelections.StartTime = activityModel.ActivityType == ActivityType.Activity ? activityModel.StartTime : comboBoxStartTime.Tag != null ? (TimeOnly)comboBoxStartTime.Tag : activityModel.StartTime;
            ProfileSelections.Season = activityModel.ActivityType == ActivityType.Activity ? activityModel.Season : (SeasonType)comboBoxStartSeason.SelectedValue;
            ProfileSelections.Weather = activityModel.ActivityType == ActivityType.Activity ? activityModel.Weather : (WeatherType)comboBoxStartWeather.SelectedValue;
            ProfileSelections.PathId = activityModel.ActivityType == ActivityType.Activity ? activityModel.PathId : (comboBoxHeadTo.SelectedValue as PathModelHeader)?.Id;
            ProfileSelections.WagonSetId = activityModel.ActivityType == ActivityType.Activity ? activityModel.ConsistId : (comboBoxConsist.SelectedValue as WagonSetModel)?.Id;

            SetupActivityFromSelection();
        }

        private void LocomotiveChanged(WagonSetModel wagonSetModel, bool any)
        {
            if (!any && wagonSetModel?.Id == ProfileSelections.WagonSetId)
                return;

            if (!any)
            {
                _ = comboBoxLocomotive.SetComboBoxItem((IGrouping<string, WagonSetModel> grouping) => grouping.Key != anyConsist.Name && grouping.Where(w => string.Equals(w.Id, wagonSetModel?.Id, StringComparison.OrdinalIgnoreCase)).Any());
                ProfileSelections.WagonSetId = wagonSetModel?.Id;
            }
            SetupConsistsDropdown();
            _ = comboBoxConsist.SetComboBoxItem((WagonSetModel wagonSetItem) => string.Equals(wagonSetItem.Id, wagonSetModel.Id, StringComparison.OrdinalIgnoreCase));
        }

        private void ConsistChanged(WagonSetModel wagonSetModel)
        {
            if (wagonSetModel?.Id == ProfileSelections.WagonSetId)
                return;

            wagonSetModel = comboBoxConsist.SetComboBoxItem((WagonSetModel wagonSetItem) => string.Equals(wagonSetItem.Id, wagonSetModel?.Id, StringComparison.OrdinalIgnoreCase));
            ProfileSelections.WagonSetId = wagonSetModel?.Id;
            _ = comboBoxLocomotive.SetComboBoxItem((IGrouping<string, WagonSetModel> grouping) => grouping.Key != anyConsist.Name && grouping.Where(w => string.Equals(w.Id, wagonSetModel.Id, StringComparison.OrdinalIgnoreCase)).Any());
        }

        private void PathChanged(PathModelHeader pathModel)
        {
            if (pathModel?.Id == ProfileSelections.PathId)
                return;

            pathModel = comboBoxStartAt.SetComboBoxItem((IGrouping<string, PathModelHeader> grouping) => grouping.Any(p => p.Id == pathModel?.Id)).FirstOrDefault(p => p.Id == pathModel?.Id);

            ProfileSelections.PathId = pathModel?.Id;

            SetupPathEndDropdown();
            _ = comboBoxHeadTo.SetComboBoxItem((PathModelHeader pathModelItem) => string.Equals(pathModelItem.Id, pathModel.Id, StringComparison.OrdinalIgnoreCase));
        }

        private void TimetableSetChanged(TimetableModel timetableModel)
        {
            if (timetableModel?.Id == ProfileSelections.TimetableSet)
                return;

            timetableModel = comboBoxTimetableSet.SetComboBoxItem((TimetableModel timetableItem) => string.Equals(timetableModel?.Id, timetableItem.Id, StringComparison.OrdinalIgnoreCase));
            ProfileSelections.TimetableSet = timetableModel?.Id;
            SetupTimetableFromSelection();
        }

        private void TimetableChanged(IGrouping<string, TimetableTrainModel> timetableTrainModels)
        {
            if (timetableTrainModels?.Key == ProfileSelections.TimetableName)
                return;

            IGrouping<string, TimetableTrainModel> timetable = comboBoxTimetable.SetComboBoxItem((IGrouping<string, TimetableTrainModel> grouping) => string.Equals(grouping.Key, timetableTrainModels?.Key, StringComparison.OrdinalIgnoreCase));

            ProfileSelections.TimetableName = timetableTrainModels.Key;

            SetupTimetableTrainsDropdown();
        }

        private void TimetableTrainChanged(TimetableTrainModel timetableTrainModel)
        {
            if (timetableTrainModel?.Id == ProfileSelections.TimetableTrain)
                return;

            timetableTrainModel = comboBoxTimetableTrain.SetComboBoxItem((TimetableTrainModel timetableTrainItem) => string.Equals(timetableTrainModel?.Id, timetableTrainItem.Id, StringComparison.OrdinalIgnoreCase));

            ProfileSelections.TimetableTrain = timetableTrainModel.Id;
        }

        private void TimetableWeatherChanged(WeatherModelHeader weatherModel)
        {
            if (weatherModel?.Id == ProfileSelections.WeatherChanges)
                return;

            weatherModel = comboBoxTimetableWeatherFile.SetComboBoxItem((WeatherModelHeader weatherItem) => string.Equals(weatherItem.Id, weatherModel?.Id, StringComparison.OrdinalIgnoreCase));

            ProfileSelections.WeatherChanges = weatherModel?.Id;
        }

        #region setup from selections
        private async Task SetupFolderFromSelection()
        {
            if (InvokeRequired)
            {
                await InvokeAsync(async (ct) => { await SetupFolderFromSelection().ConfigureAwait(false); }).ConfigureAwait(false);
                return;
            }

            FolderModel contentFolder = comboBoxFolder.SetComboBoxItem((FolderModel folderItem) => string.Equals(folderItem.Name, ProfileSelections?.FolderName, StringComparison.OrdinalIgnoreCase));

            ImmutableArray<RouteModelHeader> routeModels = ImmutableArray<RouteModelHeader>.Empty;
            ImmutableArray<WagonSetModel> consistModels = ImmutableArray<WagonSetModel>.Empty;
            ImmutableArray<WagonReferenceModel> locomotives = ImmutableArray<WagonReferenceModel>.Empty;

            if (contentFolder != null)
            {
                ctsFolderLoading = await ctsFolderLoading.ResetCancellationTokenSource(semaphoreSlim, true).ConfigureAwait(false);

                try
                {
                    routeModels = await contentFolder.GetRoutes(ctsFolderLoading.Token).ConfigureAwait(false);
                    consistModels = await contentFolder.GetWagonSets(ctsFolderLoading.Token).ConfigureAwait(false);
                    locomotives = await contentFolder.GetLocomotives(ctsFolderLoading.Token).ConfigureAwait(false);
                }
                catch (TaskCanceledException) { return; }
            }

            SetupRoutesDropdown(routeModels);
            SetupLocomotivesDropdown(consistModels);
            await SetupRouteFromSelection().ConfigureAwait(false);
        }

        private async Task SetupRouteFromSelection() 
        {
            if (InvokeRequired)
            {
                await InvokeAsync(async (ct) => { await SetupRouteFromSelection().ConfigureAwait(false); }).ConfigureAwait(false);
                return;
            }

            RouteModelHeader routeModel = comboBoxRoute.SetComboBoxItem((RouteModelHeader routeModelItem) => string.Equals(routeModelItem.Id, ProfileSelections?.RouteId, StringComparison.OrdinalIgnoreCase));

            ProfileSelections.RouteId = routeModel?.Id;

            ImmutableArray<PathModelHeader> pathModels = ImmutableArray<PathModelHeader>.Empty;
            ImmutableArray<ActivityModelHeader> activityModels = ImmutableArray<ActivityModelHeader>.Empty;
            ImmutableArray<WeatherModelHeader> timetableWeatherFiles = ImmutableArray<WeatherModelHeader>.Empty;
            ImmutableArray<TimetableModel> timetableModels = ImmutableArray<TimetableModel>.Empty;

            if (routeModel != null)
            {
                ctsRouteLoading = await ctsRouteLoading.ResetCancellationTokenSource(semaphoreSlim, true).ConfigureAwait(false);
                try
                {
                    pathModels = await routeModel.GetPaths(ctsRouteLoading.Token).ConfigureAwait(false);
                    activityModels = await routeModel.GetActivities(ctsRouteLoading.Token).ConfigureAwait(false);
                    timetableModels = await routeModel.GetTimetables(ctsRouteLoading.Token).ConfigureAwait(false);
                    timetableWeatherFiles = await routeModel.GetWeatherFiles(ctsRouteLoading.Token).ConfigureAwait(false);
                }
                catch (TaskCanceledException) { }
            }

            SetupActivitiesDropdown(activityModels);
            SetupPathStartDropdown(pathModels);
            SetupPathEndDropdown();

            SetupTimetableSetDropdown(timetableModels);
            SetupTimetableWeatherDropdown(timetableWeatherFiles);

            SetupActivityFromSelection();
            SetupTimetableFromSelection();
        }

        private void SetupActivityFromSelection()
        {
            if (InvokeRequired)
            {
                Invoke(SetupActivityFromSelection);
                return;
            }

            bool exploreActivity = ProfileSelections != null && (ProfileSelections.ActivityType is ActivityType.ExploreActivity or ActivityType.Explorer);
            bool activity = exploreActivity || (ProfileSelections?.ActivityType is ActivityType.Activity);
            radioButtonModeActivity.Checked = !(radioButtonModeTimetable.Checked = ProfileSelections.ActivityType == ActivityType.TimeTable);

            // values
            _ = comboBoxStartSeason.SetComboBoxItem((ComboBoxItem<SeasonType> cbi) => cbi.Value == ProfileSelections.Season);
            _ = comboBoxStartWeather.SetComboBoxItem((ComboBoxItem<WeatherType> cbi) => cbi.Value == ProfileSelections.Weather);

            comboBoxStartTime.Text = $"{ProfileSelections.StartTime:HH\\:mm\\:ss}";
            comboBoxStartTime.Tag = ProfileSelections.StartTime;

            ActivityModelHeader activityModel = null;

            if (activity)
            {
                activityModel = comboBoxActivity.SetComboBoxItem((ActivityModelHeader activityItem) => string.Equals(activityItem.Id, ProfileSelections.ActivityId, StringComparison.OrdinalIgnoreCase));
            }
            else if (exploreActivity)
            {
                activityModel = comboBoxActivity.SetComboBoxItem((ActivityModelHeader activityItem) => activityItem.ActivityType == ProfileSelections.ActivityType);
            }

            _ = comboBoxLocomotive.SetComboBoxItem((IGrouping<string, WagonSetModel> grouping) => grouping.Key != anyConsist.Name && grouping.Where(w => string.Equals(w.Id, ProfileSelections.WagonSetId, StringComparison.OrdinalIgnoreCase)).Any());
            SetupConsistsDropdown();
            _ = comboBoxConsist.SetComboBoxItem((ComboBoxItem<WagonSetModel> cbi) => string.Equals(cbi.Value.Id, ProfileSelections.WagonSetId, StringComparison.OrdinalIgnoreCase));

            _ = comboBoxStartAt.SetComboBoxItem((IGrouping<string, PathModelHeader> grouping) => grouping.Where(p => string.Equals(p.Id, ProfileSelections.PathId, StringComparison.OrdinalIgnoreCase)).Any());
            SetupPathEndDropdown();
            _ = comboBoxHeadTo.SetComboBoxItem((ComboBoxItem<PathModelHeader> cbi) => string.Equals(ProfileSelections.PathId, cbi.Value.Id, StringComparison.OrdinalIgnoreCase));

            if (radioButtonModeActivity.Checked)
            {
                ProfileSelections.ActivityId = activityModel?.Id;
                ProfileSelections.ActivityType = activityModel?.ActivityType ?? ActivityType.Explorer;
                ProfileSelections.StartTime = activityModel?.ActivityType == ActivityType.Activity ? activityModel.StartTime : comboBoxStartTime.Tag != null ? (TimeOnly)comboBoxStartTime.Tag : activityModel.StartTime;
                ProfileSelections.Season = activityModel?.ActivityType == ActivityType.Activity ? activityModel.Season : comboBoxStartSeason.SelectedValue!= null ? (SeasonType)comboBoxStartSeason.SelectedValue : ProfileSelections.Season;
                ProfileSelections.Weather = activityModel?.ActivityType == ActivityType.Activity ? activityModel.Weather : comboBoxStartWeather.SelectedValue!= null ? (WeatherType)comboBoxStartWeather.SelectedValue: ProfileSelections.Weather;
                ProfileSelections.PathId = activityModel?.ActivityType == ActivityType.Activity ? activityModel.PathId : (comboBoxHeadTo.SelectedValue as PathModelHeader)?.Id;
                ProfileSelections.WagonSetId = activityModel?.ActivityType == ActivityType.Activity ? activityModel.ConsistId : (comboBoxConsist.SelectedValue as WagonSetModel)?.Id;
            }

            //enabled
            UpdateEnabled();
            ShowDetails();
        }

        private void SetupTimetableFromSelection()
        {
            if (InvokeRequired)
            {
                Invoke(SetupTimetableFromSelection);
                return;
            }

            // values
            _ = comboBoxStartSeason.SetComboBoxItem((ComboBoxItem<SeasonType> cbi) => cbi.Value == ProfileSelections.Season);
            _ = comboBoxStartWeather.SetComboBoxItem((ComboBoxItem<WeatherType> cbi) => cbi.Value == ProfileSelections.Weather);

            TimetableModel timetableModel = comboBoxTimetableSet.SetComboBoxItem((TimetableModel timetableItem) => string.Equals(timetableItem.Id, ProfileSelections.TimetableSet, StringComparison.OrdinalIgnoreCase));
            SetupTimetableDropdown();
            IGrouping<string, TimetableTrainModel> timetable = comboBoxTimetable.SetComboBoxItem((IGrouping<string, TimetableTrainModel> grouping) => string.Equals(grouping.Key, ProfileSelections.TimetableName, StringComparison.OrdinalIgnoreCase));
            SetupTimetableTrainsDropdown();
            TimetableTrainModel timetableTrainModel = comboBoxTimetableTrain.SetComboBoxItem((TimetableTrainModel timetableTrainItem) => string.Equals(timetableTrainItem.Id, ProfileSelections.TimetableTrain, StringComparison.OrdinalIgnoreCase));

            WeatherModelHeader weatherModel = comboBoxTimetableWeatherFile.SetComboBoxItem((WeatherModelHeader weatherItem) => string.Equals(weatherItem.Id, ProfileSelections.WeatherChanges, StringComparison.OrdinalIgnoreCase));
            comboBoxTimetableDay.SelectedIndex = (int)ProfileSelections.TimetableDay;

            if (radioButtonModeTimetable.Checked)
            {
                ProfileSelections.ActivityType = ActivityType.TimeTable;
                ProfileSelections.TimetableSet = timetableModel?.Id;
                ProfileSelections.TimetableName = timetable?.Key;
                ProfileSelections.TimetableTrain = timetableTrainModel?.Id;
                ProfileSelections.WeatherChanges = weatherModel?.Id;
            }

            UpdateEnabled();
            ShowDetails();
        }
        #endregion
    }
}
