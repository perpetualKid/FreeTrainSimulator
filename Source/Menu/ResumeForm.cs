// COPYRIGHT 2012, 2013, 2014 by the Open Rails project.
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

/*
This form adds the ability to save the state of the simulator (a SavePoint) multiple times.
Savepoints are made to the folder Program.UserDataFolder (e.g.
    C:\Users\Chris\AppData\Roaming\Open Rails\ 
and take the form  <activity file name> <date> <time>.save. E.g.
    yard_two 2012-03-20 22.07.36.save

As Savepoints for all routes are saved in the same folder and activity file names might be common to several routes, 
the date and time elements ensure that the SavePoint file names are unique.

If the player is not running an activity but exploring a route, the filename takes the form  
<route folder name> <date> <time>.save. E.g.
    USA2 2012-03-20 22.07.36.save

The ActivityRunner program takes switches; one of these is -resume
The -resume switch can now take a SavePoint file name as a parameter. E.g.
    ActivityRunner.exe -resume "yard_two 2012-03-20 22.07.36"
or
    ActivityRunner.exe -resume "yard_two 2012-03-20 22.07.36.save"

If no parameter is provided, then ActivityRunner uses the most recent SavePoint.

New versions of Open Rails may be incompatible with Savepoints made by older versions. A mechanism is provided
here to reject Savepoints which are definitely incompatible and warn of Savepoints that may be incompatible. A SavePoint that
is marked as "may be incompatible" may not be resumed successfully by the ActivityRunner which will
stop and issue an error message.

Some problems remain (see comments in the code):
1. A screen-capture image is saved along with the SavePoint. The intention is that this image should be a thumbnail
   but I can't find how to code this successfully. In the meantime, the screen-capture image that is saved is full-size 
   but displayed as a thumbnail.
*/

using System;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Imported.Shim;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

using GetText;
using GetText.WindowsForms;

namespace FreeTrainSimulator.Menu
{
    public partial class ResumeForm : Form
    {
        private readonly ProfileUserSettingsModel userSettings;
        private readonly ProfileSelectionsModel profileSelectionsModel;
        private readonly RouteModelHeader route;
        private readonly ActivityModelHeader activity;
        private readonly TimetableModel timeTable;
        private ImmutableArray<SavePointModel> savePoints;
        private ImmutableDictionary<string, string> localReplayProfiles = ImmutableDictionary<string, string>.Empty;
        private ImmutableHashSet<string> localPreviousReplaySaves = ImmutableHashSet<string>.Empty;
        private CancellationTokenSource ctsLoader;
        private readonly SemaphoreSlim semaphoreSlim = new SemaphoreSlim(1);

        public string SelectedSaveFile { get; private set; }
        public GamePlayAction SelectedAction { get; private set; }
        private readonly bool multiplayer;
        private readonly bool manualSavesAvailable;

        private readonly Catalog catalog;
        private readonly DeletedSaveStore deletedSaves;

        public ResumeForm()
        {
            InitializeComponent();
        }

        internal ResumeForm(ProfileUserSettingsModel userSettings, ProfileSelectionsModel profileSelections, RouteModelHeader route, ActivityModelHeader activity, TimetableModel timeTable, string profileName, bool multiplayer)
            : this()
        {
            catalog = CatalogManager.Catalog;
            deletedSaves = new DeletedSaveStore(RuntimeInfo.UserDataFolder, Path.Combine(RuntimeInfo.UserDataFolder, "Save Trash"));
            Localizer.Localize(this, catalog);
            checkBoxReplayPauseBeforeEnd.Text = catalog.GetString("Pause manual replay at end");
            useManualReplay.Text = catalog.GetString("Use manual replay for this save");
            string replayHint = catalog.GetString("When both histories exist, right-click or press Shift+F10 to choose manual replay.");
            toolTip.SetToolTip(buttonReplayFromStart, replayHint);
            toolTip.SetToolTip(buttonReplayFromPreviousSave, replayHint);
            toolTip.SetToolTip(buttonUndelete, catalog.GetString("Restores deleted saves to their original folders without replacing existing files."));

            this.userSettings = userSettings;
            this.profileSelectionsModel = profileSelections;
            this.route = route;
            this.activity = activity;
            this.timeTable = timeTable;
            this.multiplayer = multiplayer;
            manualSavesAvailable = route != null;

            checkBoxReplayPauseBeforeEnd.Checked = userSettings.ReplayPause;
            numericReplayPauseBeforeEnd.Value = userSettings.ReplayPauseDuration;

            GridSaves_SelectionChanged(null, null);

            if (this.manualSavesAvailable)
            {
                Text += profileSelections.ActivityType switch
                {
                    ActivityType.Explorer => $" - {route.Name} - {catalog.GetString("Explore Route")}",
                    ActivityType.ExploreActivity => $" - {route.Name} - {catalog.GetString("Explore in Activity Mode")}",
                    ActivityType.Activity => $" - {route.Name} - {activity?.Name}",
                    ActivityType.TimeTable => $" - {route.Name} - {timeTable?.Name}",
                    _ => throw new NotImplementedException(),
                };
            }

            if (multiplayer)
            {
                Text += $" - {catalog.GetString("Multiplayer")} ";
                resumeTabs.Hide();
                multiplayerSavesPanel.Controls.Add(tableLayoutPanel);
                multiplayerSavesPanel.Show();
            }
            else
                ConfigureRecoveryTab(profileName);
        }

        private async void ResumeForm_Shown(object sender, EventArgs e)
        {
            if (deletedSaves == null)
                return;

            try
            {
                deletedSaves.RecoverInterruptedMoves();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not check for interrupted save moves: {error.Message}");
            }
            if (manualSavesAvailable)
                await LoadSavePointsAsync().ConfigureAwait(true);
        }

        private void ResumeForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (recoveryLoader != null && !recoveryLoader.IsCancellationRequested)
            {
                recoveryLoader.Cancel();
                recoveryLoader.Dispose();
            }
            if (null != ctsLoader && !ctsLoader.IsCancellationRequested)
            {
                ctsLoader.Cancel();
                ctsLoader.Dispose();
            }
        }

        /// <summary>
        /// Clean up any resources being used.
        /// </summary>
        /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                semaphoreSlim?.Dispose();
                components?.Dispose();
                ctsLoader?.Dispose();
                recoveryLoader?.Dispose();
            }
            base.Dispose(disposing);
        }


        private async Task LoadSavePointsAsync()
        {
            if (!manualSavesAvailable)
                return;

            ctsLoader = await ctsLoader.ResetCancellationTokenSource(semaphoreSlim, true).ConfigureAwait(true);
            CancellationToken token = ctsLoader.Token;
            try
            {
                await LoadSavePointsAsync(token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
        }

        private async Task LoadSavePointsAsync(CancellationToken token)
        {
            StringBuilder warnings = new StringBuilder();
            string prefix = string.Empty;

            prefix = profileSelectionsModel.ActivityType switch
            {
                ActivityType.Explorer => route.SavePointName(ActivityType.Explorer),
                ActivityType.ExploreActivity => route.SavePointName(ActivityType.ExploreActivity),
                ActivityType.Activity => route.SavePointName(activity),
                ActivityType.TimeTable => route.SavePointName(timeTable),
                _ => throw new NotImplementedException(),
            };

            ImmutableArray<RouteModelHeader> globalRoutes = await route.Parent.GetRoutes(token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();

            ImmutableArray<SavePointModel> loadedSavePoints = await route.RefreshSavePoints(prefix, token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            savePoints = loadedSavePoints;
            savePoints = savePoints.Where(s => (!s.MultiplayerGame ^ multiplayer)).
                // SavePacks are all in the same folder and activities may have the same name 
                // (e.g. Short Passenger Run shrtpass.act) but belong to a different route,
                // so pick only the activities for the current route.
                Where(s => string.Equals(s.Route, route.Id, StringComparison.OrdinalIgnoreCase)).
                // In case you receive a SavePack where the activity is recognised but the route has been renamed.
                // Checks the route is not in your list of routes.
                // If so, add it with a warning.
                Where(s => globalRoutes.Any(route => string.Equals(s.Route, route.Id, StringComparison.OrdinalIgnoreCase))).
                OrderByDescending(s => s.RealTime).
                ThenBy(s => s.SourceFile(), StringComparer.OrdinalIgnoreCase).
                ToImmutableArray();
            localReplayProfiles = ImmutableDictionary<string, string>.Empty;
            localPreviousReplaySaves = ImmutableHashSet<string>.Empty;
            saveBindingSource.DataSource = savePoints;
            foreach (DataGridViewRow row in gridSaves.Rows)
            {
                if (row.DataBoundItem is SavePointModel savePoint)
                    row.Cells[realTimeDataGridViewTextBoxColumn.Index].ToolTipText = savePoint.SourceFile();
            }

            GridSaves_SelectionChanged(null, null);
            if (!multiplayer && profileSelectionsModel.ActivityType is ActivityType.Explorer or ActivityType.ExploreActivity or ActivityType.Activity)
                await LoadLocalCheckpointReplayAsync(token).ConfigureAwait(true);
            // Show warning after the list has been updated as this is more useful.

            int invalidCount = 0;
            foreach (SavePointModel item in savePoints)
            {
                if (item.ValidState == false)
                {
                    warnings?.Append(catalog.GetString($"Error: File '{item.Name}' is invalid or corrupted.\n"));
                    invalidCount++;
                }
            }

            if (invalidCount > 0)
            {
                labelInvalidSaves.Text = catalog.GetString(
                     "To prevent crashes and unexpected behaviour, saved states from older versions may be invalid and fail to restore.\n") +
                     catalog.GetString("{0} of {1} saves for this route can not be validated.", invalidCount, savePoints.Length);
                MessageBox.Show(warnings.ToString(), $"{RuntimeInfo.ProductName} {VersionInfo.Version}");
            }
            else
            {
                labelInvalidSaves.Text = string.Empty;
            }
        }

        private int localReplayCatalogVersion;
        private bool loadingLocalReplayCatalog;

        private async Task LoadLocalCheckpointReplayAsync(CancellationToken token)
        {
            int version = ++localReplayCatalogVersion;
            loadingLocalReplayCatalog = true;
            localReplayProfiles = ImmutableDictionary<string, string>.Empty;
            localPreviousReplaySaves = ImmutableHashSet<string>.Empty;
            if (gridSaves.SelectedRows.Count > 0 && saveBindingSource.Current is SavePointModel current)
                UpdateSaveReplayActions(current);
            ImmutableArray<string> candidates = [.. savePoints.Where(save => save.ValidState != false)
                .Select(save => save.SourceFile())];
            try
            {
                ImmutableDictionary<string, (Guid SessionId, Guid CheckpointId, string ProfileName)> discovered =
                    await SaveTimelineCatalog.DiscoverLocalReplayCheckpointsAsync(candidates, RuntimeInfo.RecoveryFolder, profileSelectionsModel.ActivityType, token).ConfigureAwait(true);
                if (discovered.IsEmpty)
                    return;
                ImmutableArray<ProfileModel> profiles = await ((ProfileModel)null).GetProfiles(token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (IsDisposed || Disposing || version != localReplayCatalogVersion)
                    return;
                discovered = discovered.RemoveRange(discovered.Where(pair => !string.Equals(pair.Value.ProfileName, userSettings.Name, StringComparison.OrdinalIgnoreCase)
                    && profiles.GetByName(pair.Value.ProfileName) == null).Select(pair => pair.Key));
                localReplayProfiles = discovered.ToImmutableDictionary(pair => pair.Key, pair => pair.Value.ProfileName, StringComparer.OrdinalIgnoreCase);
                // Only ActivityRunner can tell which marker came first, including same-clock saves.
                if (profileSelectionsModel.ActivityType != ActivityType.Activity)
                    localPreviousReplaySaves = discovered.GroupBy(pair => pair.Value.SessionId)
                        .Where(group => group.Select(pair => pair.Value.CheckpointId).Distinct().Skip(1).Any())
                        .SelectMany(group => group.Select(pair => pair.Key)).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Trace.TraceWarning($"Could not list local checkpoint replay profiles: {error.Message}");
            }
            finally
            {
                if (!IsDisposed && !Disposing && version == localReplayCatalogVersion)
                {
                    loadingLocalReplayCatalog = false;
                    if (gridSaves.SelectedRows.Count > 0 && saveBindingSource.Current is SavePointModel savePoint)
                        UpdateSaveReplayActions(savePoint);
                }
            }
        }

        private bool AcceptUseOfNonvalidSave(SavePointModel savePoint)
        {
            DialogResult reply = MessageBox.Show(catalog.GetString(
                $"Restoring from a save made by version {savePoint.Version} of {RuntimeInfo.ProductName} may be incompatible with current version {VersionInfo.Version}.\n\nPlease do not report any problems that may result.\n\nContinue?"),
                $"{RuntimeInfo.ProductName} {VersionInfo.Version}", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            return reply == DialogResult.Yes;
        }

        private void ResumeSave()
        {
            if (saveBindingSource.Current is SavePointModel savePoint)
            {
                if (savePoint.ValidState != false)// && Found(save)) // I.e. true or null. Check is for safety as buttons should be disabled if SavePoint is invalid.
                {
                    if (savePoint.ValidState == null)
                        if (!AcceptUseOfNonvalidSave(savePoint))
                            return;

                    SelectedSaveFile = savePoint.SourceFile();
                    SelectedAction = GamePlayAction.SingleplayerResume;
                    DialogResult = DialogResult.OK;
                }
            }
        }

        private void GridSaves_SelectionChanged(object sender, EventArgs e)
        {
            if (deletedSaves == null)
                return;

            useManualReplay.Checked = false;
            // Clean up old thumbnail.
            if (pictureBoxScreenshot.Image != null)
            {
                pictureBoxScreenshot.Image.Dispose();
                pictureBoxScreenshot.Image = null;
            }

            // Load new thumbnail.
            if (gridSaves.SelectedRows.Count > 0 && saveBindingSource.Current is SavePointModel savePoint)
            {
                string thumbFileName = Path.ChangeExtension(savePoint.SourceFile(), "png");
                if (File.Exists(thumbFileName))
                {
                    using (Bitmap thumbnail = new Bitmap(thumbFileName))
                        pictureBoxScreenshot.Image = new Bitmap(thumbnail);
                }

                buttonDelete.Enabled = true;
                buttonResume.Enabled = savePoint.ValidState != false;
                UpdateSaveReplayActions(savePoint);
            }
            else
            {
                buttonDelete.Enabled = buttonResume.Enabled = false;
                UpdateSaveReplayActions(null);
            }

            buttonDeleteInvalid.Enabled = true; // Always enabled because there may be Saves to be deleted for other activities not just this one.
            try
            {
                buttonUndelete.Enabled = deletedSaves.EnumerateDeletedSaves().Any();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not list deleted saves: {error.Message}");
                buttonUndelete.Enabled = false;
            }
        }

        private void GridSaves_DoubleClick(object sender, EventArgs e)
        {
            ResumeSave();
        }

        private void PictureBoxScreenshot_Click(object sender, EventArgs e)
        {
            ResumeSave();
        }

        private void ButtonResume_Click(object sender, EventArgs e)
        {
            ResumeSave();
        }

        private async void ButtonDelete_Click(object sender, EventArgs e)
        {
            ImmutableArray<string> selectedPaths = [.. gridSaves.SelectedRows.Cast<DataGridViewRow>()
                .Select(row => row.DataBoundItem).OfType<SavePointModel>().Select(save => save.SourceFile())];
            if (!selectedPaths.IsEmpty)
            {
                gridSaves.ClearSelection();
                MoveSaveGroups(selectedPaths, restore: false);
                await RefreshAfterSaveMovesAsync().ConfigureAwait(true);
            }
        }

        private void MoveSaveGroups(ImmutableArray<string> savePaths, bool restore)
        {
            bool failed = false;
            foreach (string savePath in savePaths)
            {
                try
                {
                    if (restore)
                        deletedSaves.Restore(savePath);
                    else
                        deletedSaves.Delete(savePath);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Trace.TraceWarning($"Could not {(restore ? "restore" : "delete")} save '{savePath}': {error.Message}");
                    failed = true;
                }
            }
            if (failed)
                MessageBox.Show(this, restore
                    ? catalog.GetString("Some deleted saves could not be restored. Existing files were not replaced. Check the log for details.")
                    : catalog.GetString("Some saves could not be deleted. Existing files were not replaced. Check the log for details."), Text);
        }

        private async void ButtonUndelete_Click(object sender, EventArgs e)
        {
            try
            {
                MoveSaveGroups([.. deletedSaves.EnumerateDeletedSaves()], restore: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not list deleted saves: {error.Message}");
                MessageBox.Show(this, catalog.GetString("Could not read the deleted saves. Check the log for details."), Text);
            }
            await RefreshAfterSaveMovesAsync().ConfigureAwait(true);
        }

        private async void ButtonDeleteInvalid_Click(object sender, EventArgs e)
        {
            gridSaves.ClearSelection();
            MoveSaveGroups([.. savePoints.Where(save => save.ValidState == false).Select(save => save.SourceFile())], restore: false);
            await RefreshAfterSaveMovesAsync().ConfigureAwait(true);
        }

        private async Task RefreshAfterSaveMovesAsync()
        {
            await LoadSavePointsAsync().ConfigureAwait(true);
            if (recoveryLoaded && !IsDisposed)
                await RefreshLinkedCheckpointsAsync(ctsLoader?.Token ?? CancellationToken.None).ConfigureAwait(true);
        }

        private enum SaveReplaySource { None, LocalJournal, PortableJournal, Manual }

        private SaveReplaySource SelectReplaySource(SavePointModel savePoint, bool fromPrevious)
        {
            if (multiplayer || savePoint == null || savePoint.ValidState == false)
                return SaveReplaySource.None;

            string path = savePoint.SourceFile();
            if (useManualReplay?.Checked == true && HasLegacyReplay(savePoint))
                return SaveReplaySource.Manual;
            bool portable = HasPortableReplay(savePoint);
            if (portable && !fromPrevious)
                return SaveReplaySource.PortableJournal;
            if (loadingLocalReplayCatalog || movingRecoverySession)
                return SaveReplaySource.None;
            if (localReplayProfiles.ContainsKey(path) && (!fromPrevious || localPreviousReplaySaves.Contains(path)))
                return SaveReplaySource.LocalJournal;
            return HasLegacyReplay(savePoint) ? SaveReplaySource.Manual : SaveReplaySource.None;
        }

        private void ButtonReplayFromStart_Click(object sender, EventArgs e) => SelectSaveReplay(false);

        private void UseManualReplay_Click(object sender, EventArgs e) => UpdateSaveReplayActions(saveBindingSource.Current as SavePointModel);

        private void UpdateSaveReplayActions(SavePointModel savePoint)
        {
            SaveReplaySource previous = SelectReplaySource(savePoint, true);
            SaveReplaySource origin = SelectReplaySource(savePoint, false);
            if (useManualReplay != null)
                useManualReplay.Enabled = savePoint != null && !multiplayer && savePoint.ValidState != false && HasLegacyReplay(savePoint)
                    && (localReplayProfiles.ContainsKey(savePoint.SourceFile()) || HasPortableReplay(savePoint));
            buttonReplayFromPreviousSave.Enabled = previous != SaveReplaySource.None;
            buttonReplayFromStart.Enabled = origin != SaveReplaySource.None;
            checkBoxReplayPauseBeforeEnd.Enabled = numericReplayPauseBeforeEnd.Enabled = label1.Enabled =
                previous == SaveReplaySource.Manual || origin == SaveReplaySource.Manual;
        }

        private static bool HasLegacyReplay(SavePointModel savePoint) =>
            File.Exists(Path.ChangeExtension(savePoint.SourceFile(), FileNameExtensions.ReplayFile));

        private bool HasPortableReplay(SavePointModel savePoint) =>
            profileSelectionsModel.ActivityType != ActivityType.Activity
            && File.Exists(Path.ChangeExtension(savePoint.SourceFile(), FileNameExtensions.JournalReplayFile))
            && File.Exists(Path.ChangeExtension(savePoint.SourceFile(), FileNameExtensions.TimelineFile));

        private void ButtonReplayFromPreviousSave_Click(object sender, EventArgs e) => SelectSaveReplay(true);

        private void SelectSaveReplay(bool fromPrevious)
        {
            if (saveBindingSource.Current is not SavePointModel savePoint)
                return;
            SaveReplaySource source = SelectReplaySource(savePoint, fromPrevious);
            if (source == SaveReplaySource.None)
                return;
            if (source == SaveReplaySource.Manual)
            {
                SelectedAction = fromPrevious ? GamePlayAction.SingleplayerReplayFromSave : GamePlayAction.SingleplayerReplay;
                InitiateReplay(!fromPrevious);
                return;
            }

            if (savePoint.ValidState == null && !AcceptUseOfNonvalidSave(savePoint))
                return;
            SelectedReplayCheckpointPath = savePoint.SourceFile();
            SelectedRecoveryProfile = source == SaveReplaySource.LocalJournal ? localReplayProfiles[SelectedReplayCheckpointPath] : null;
            SelectedCheckpointPlayback = fromPrevious ? CheckpointPlayback.FromPrevious : CheckpointPlayback.FromOrigin;
            DialogResult = DialogResult.OK;
        }

        private void InitiateReplay(bool fromStart)
        {
            SavePointModel savePoint = saveBindingSource.Current as SavePointModel;
            //            if (Found(save))
            {
                if (fromStart && (savePoint.ValidState == null))
                    if (!AcceptUseOfNonvalidSave(savePoint))
                        return;

                SelectedSaveFile = savePoint.SourceFile();
                userSettings.ReplayPause = checkBoxReplayPauseBeforeEnd.Checked;
                userSettings.ReplayPauseDuration = (int)numericReplayPauseBeforeEnd.Value;
                DialogResult = DialogResult.OK; // Anything but DialogResult.Cancel
            }
        }

        private async void ButtonImportExportSaves_Click(object sender, EventArgs e)
        {
            SavePointModel savePoint = saveBindingSource.Current as SavePointModel;
            using (ImportExportSaveForm form = new ImportExportSaveForm(savePoint, profileSelectionsModel.ActivityType, catalog))
            {
                form.ShowDialog();
            }
            await LoadSavePointsAsync().ConfigureAwait(true);
        }

        /*
        /// <summary>
        /// Saves may come from other, foreign installations (i.e. not this PC). 
        /// They can be replayed or resumed on this PC but they will contain activity / path / consist filenames
        /// and these may be inappropriate for this PC, typically having a different path.
        /// This method tries to use the paths in the SavePoint if they exist on the current PC. 
        /// If not, it prompts the user to locate a matching file from those on the current PC.
        /// 
        /// The save file is then modified to contain filename(s) from the current PC instead.
        /// </summary>
        // TODO 20240502 Refactor for new savestate format
        private bool Found(SavePoint save)
        {
            if (SelectedAction == GamePlayAction.SinglePlayerTimetableGame)
            {
                return true; // no additional actions required for timetable resume
            }
            else
            {
                string[] savedArgs = Array.Empty<string>();
                try
                {
                    using (BinaryReader inf = new BinaryReader(new FileStream(save.File, FileMode.Open, FileAccess.Read)))
                    {
                        string version = inf.ReadString();
                        string routeName = inf.ReadString();
                        bool isMultiPlayer = false;
                        if (routeName == "$Multipl$")
                        {
                            isMultiPlayer = true;
                            routeName = inf.ReadString(); // Route name
                        }
                        string pathName = inf.ReadString();
                        int gameTime = inf.ReadInt32();
                        long realTime = inf.ReadInt64();
                        float currentTileX = inf.ReadSingle();
                        float currentTileZ = inf.ReadSingle();
                        float initialTileX = inf.ReadSingle();
                        float initialTileZ = inf.ReadSingle();
                        int tempInt = inf.ReadInt32();
                        savedArgs = new string[tempInt];
                        for (int i = 0; i < savedArgs.Length; i++)
                            savedArgs[i] = inf.ReadString();

                        // Re-locate files if saved on another PC
                        bool rewriteNeeded = false;
                        // savedArgs[0] contains Activity or Path filepath
                        string filePath = savedArgs[0];
                        if (!File.Exists(filePath))
                        {
                            // Show the dialog and get result.
                            openFileDialog1.InitialDirectory = FolderStructure.Current.Folder;
                            openFileDialog1.FileName = Path.GetFileName(filePath);
                            openFileDialog1.Title = catalog.GetString($"Find location for file {filePath}");
                            if (openFileDialog1.ShowDialog() != DialogResult.OK)
                                return false;
                            rewriteNeeded = true;
                            savedArgs[0] = openFileDialog1.FileName;
                        }
                        if (savedArgs.Length > 1)  // Explore, not Activity
                        {
                            // savedArgs[1] contains Consist filepath
                            filePath = savedArgs[1];
                            if (!File.Exists(filePath))
                            {
                                // Show the dialog and get result.
                                openFileDialog1.InitialDirectory = FolderStructure.Current.Folder;
                                openFileDialog1.FileName = Path.GetFileName(filePath);
                                openFileDialog1.Title = catalog.GetString($"Find location for file {filePath}");
                                if (openFileDialog1.ShowDialog() != DialogResult.OK)
                                    return false;
                                rewriteNeeded = true;
                                savedArgs[1] = openFileDialog1.FileName;
                            }
                        }
                        if (rewriteNeeded)
                        {
                            using (BinaryWriter outf = new BinaryWriter(new FileStream(save.File + ".tmp", FileMode.Create, FileAccess.Write)))
                            {
                                // copy the start of the file
                                outf.Write(version);
                                if (isMultiPlayer)
                                    outf.Write("$Multipl$");
                                outf.Write(routeName);
                                outf.Write(pathName);
                                outf.Write(gameTime);
                                outf.Write(realTime);
                                outf.Write(currentTileX);
                                outf.Write(currentTileZ);
                                outf.Write(initialTileX);
                                outf.Write(initialTileZ);
                                outf.Write(savedArgs.Length);
                                // copy the pars which may have changed
                                for (int i = 0; i < savedArgs.Length; i++)
                                    outf.Write(savedArgs[i]);
                                // copy the rest of the file
                                while (inf.BaseStream.Position < inf.BaseStream.Length)
                                {
                                    outf.Write(inf.ReadByte());
                                }
                            }
                            inf.Close();
                            File.Replace(save.File + ".tmp", save.File, null);
                        }
                        else
                        {
                            inf.Close();
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is FileNotFoundException)
                {
                    MessageBox.Show(catalog.GetString($"Could not change file location from {save.File} to {savedArgs.FirstOrDefault()}."));
                }
            }
            return true;
        }
        */

        private void GridSaves_DataError(object sender, DataGridViewDataErrorEventArgs e)
        {
            if (!gridSaves.IsCurrentRowDirty)
                throw e.Exception;
        }
    }
}
