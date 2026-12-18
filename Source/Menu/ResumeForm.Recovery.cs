using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;

using FreeTrainSimulator.Models.Imported.Persistence;
using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

namespace FreeTrainSimulator.Menu
{
    public partial class ResumeForm
    {
        private CancellationTokenSource recoveryLoader;
        private ImmutableArray<RecoveryCandidate> recoveryCandidates = ImmutableArray<RecoveryCandidate>.Empty;
        private readonly Dictionary<string, RecoverySummary> recoverySummaries = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ListViewItem> recoveryRows = new(StringComparer.Ordinal);
        private ImmutableArray<ProfileModel> recoveryProfiles = ImmutableArray<ProfileModel>.Empty;
        private ILookup<Guid, SaveTimelineCheckpoint> linkedCheckpoints;
        private ImmutableArray<SaveTimelineCheckpoint> selectedRunCheckpoints = [];
        private bool recoveryLoaded;
        private bool movingRecoverySession;
        private string recoveryCurrentProfile;

        internal RecoveryCandidate SelectedRecoveryCandidate { get; private set; }
        internal string SelectedRecoveryProfile { get; private set; }
        internal string SelectedLinkedSavePath { get; private set; }
        internal string SelectedReplayCheckpointPath { get; private set; }
        internal enum CheckpointPlayback { Seek, FromOrigin, FromPrevious }
        internal CheckpointPlayback SelectedCheckpointPlayback { get; private set; }
        internal bool SelectedExactContinue { get; private set; }

        private void ConfigureRecoveryTab(string profileName)
        {
            recoveryCurrentProfile = profileName;
            savesTab.Text = catalog.GetString("Saves and replays");
            recoveryTab.Text = catalog.GetString("Recovery (preview)");
            manualSavesUnavailable.Text = catalog.GetString("Select a route and scenario in the launcher to browse manual saves.");
            recoveryProfile.Text = catalog.GetString("Profile: {0}. Select a run to see its saved checkpoints or recover from the journal.", profileName);
            recoveryFolderLabel.Text = recoveryFolderFilter.AccessibleName = catalog.GetString("Filter by content folder");
            recoveryRouteLabel.Text = recoveryRouteFilter.AccessibleName = catalog.GetString("Filter by route");
            recoveryFolderColumn.Text = catalog.GetString("Content folder");
            recoveryRouteColumn.Text = catalog.GetString("Route");
            recoveryModeColumn.Text = catalog.GetString("Mode");
            recoveryPathColumn.Text = catalog.GetString("Path");
            recoveryConsistColumn.Text = catalog.GetString("Consist");
            recoveryRecordedColumn.Text = catalog.GetString("Last recorded");
            recoverSession.Text = catalog.GetString("Recover");
            continueSession.Text = catalog.GetString("Exact Continue");
            moveRecoverySession.Text = catalog.GetString("Delete recovery session");
            showRecoveryTrash.Text = catalog.GetString("Show deleted recovery sessions");
            showRecoveryTrash.CheckedChanged += async (_, _) =>
            {
                moveRecoverySession.Text = showRecoveryTrash.Checked ? catalog.GetString("Undelete recovery session") : catalog.GetString("Delete recovery session");
                continueSession.Visible = recoverSession.Visible = !showRecoveryTrash.Checked;
                await ReloadRecoverySessionsAsync().ConfigureAwait(true);
            };
            moveRecoverySession.Click += async (_, _) => await MoveSelectedRecoverySessionAsync().ConfigureAwait(true);
            continueSession.Click += (_, _) =>
            {
                RecoveryCandidate candidate = RecoverySelection;
                string original = ResolveRecordingProfile(profileName);
                if (original == null || !RecoveryCatalog.ContinueAvailable(candidate))
                {
                    MessageBox.Show(this, catalog.GetString("The closed session or its original profile is no longer available."),
                        recoveryTab.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                SelectedRecoveryCandidate = candidate;
                SelectedRecoveryProfile = original;
                SelectedExactContinue = true;
                DialogResult = DialogResult.OK;
            };
            ConfigureCheckpointPicker(profileName);

            recoveryFolderFilter.TextChanged += (_, _) => RefreshRecoveryRows();
            recoveryRouteFilter.TextChanged += (_, _) => RefreshRecoveryRows();
            recoverySessions.SelectedIndexChanged += (_, _) => UpdateRecoverySelection();
            recoverSession.Click += (_, _) => SelectRecoverySession(profileName);

            resumeTabs.SelectedTab = manualSavesAvailable ? savesTab : recoveryTab;
            AcceptButton = manualSavesAvailable ? buttonResume : recoverSession;
            if (!manualSavesAvailable)
            {
                tableLayoutPanel.Visible = false;
                manualSavesUnavailable.Visible = true;
                Shown += async (_, _) => await LoadRecoverySessionsAsync().ConfigureAwait(true);
            }

            resumeTabs.SelectedIndexChanged += async (_, _) =>
            {
                AcceptButton = resumeTabs.SelectedTab == recoveryTab ? recoverSession : buttonResume;
                if (resumeTabs.SelectedTab == recoveryTab && Visible)
                    await LoadRecoverySessionsAsync().ConfigureAwait(true);
            };
        }

        private void ConfigureCheckpointPicker(string currentProfile)
        {
            checkpointPanel.Visible = false;
            checkpointLabel.Text = checkpointList.AccessibleName = catalog.GetString("Saved checkpoints");
            resumeCheckpoint.Text = catalog.GetString("Resume saved checkpoint");
            replayCheckpoint.Text = catalog.GetString("Replay to checkpoint");

            checkpointList.SelectedIndexChanged += (_, _) => UpdateCheckpointActions(currentProfile);
            checkpointList.Enter += (_, _) => AcceptButton = resumeCheckpoint;
            checkpointList.Leave += (_, _) => AcceptButton = resumeTabs.SelectedTab == recoveryTab ? recoverSession : buttonResume;
            resumeCheckpoint.Click += (_, _) => SelectLinkedCheckpoint();
            replayCheckpoint.Click += (_, _) =>
            {
                if (!replayCheckpoint.Enabled || checkpointList.SelectedIndex < 0)
                    return;
                string recordingProfile = ResolveRecordingProfile(currentProfile);
                if (recordingProfile == null)
                    return;
                string path = selectedRunCheckpoints[checkpointList.SelectedIndex].SavePath;
                if (!CheckpointFileAvailable(path))
                    return;
                SelectedReplayCheckpointPath = path;
                SelectedRecoveryProfile = recordingProfile;
                DialogResult = DialogResult.OK;
            };
        }

        private string ResolveRecordingProfile(string currentProfile)
        {
            RecoveryCandidate candidate = RecoverySelection;
            if (candidate == null || !recoverySummaries.TryGetValue(candidate.FolderPath, out RecoverySummary summary))
                return null;
            string originalProfile = summary?.ProfileName;
            return string.Equals(currentProfile, originalProfile, StringComparison.OrdinalIgnoreCase)
                ? currentProfile : recoveryProfiles.GetByName(originalProfile)?.Name;
        }

        private void UpdateCheckpointActions(string currentProfile)
        {
            int index = checkpointList.SelectedIndex;
            bool selected = index >= 0 && index < selectedRunCheckpoints.Length;
            resumeCheckpoint.Enabled = selected;
            replayCheckpoint.Enabled = selected && selectedRunCheckpoints[index].HasMarkerLink && ResolveRecordingProfile(currentProfile) != null;
        }

        private void SelectLinkedCheckpoint()
        {
            int index = checkpointList.SelectedIndex;
            if (index < 0 || index >= selectedRunCheckpoints.Length)
                return;

            string path = selectedRunCheckpoints[index].SavePath;
            if (!CheckpointFileAvailable(path))
                return;
            SelectedLinkedSavePath = path;
            DialogResult = DialogResult.OK;
        }

        private bool CheckpointFileAvailable(string path)
        {
            if (File.Exists(path))
                return true;
            MessageBox.Show(this, catalog.GetString("Could not open the saved checkpoint '{0}'.", Path.GetFileName(path)),
                recoveryTab.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        private RecoveryCandidate RecoverySelection => recoverySessions.SelectedItems.Count == 1
            ? (RecoveryCandidate)recoverySessions.SelectedItems[0].Tag : null;

        private void SelectRecoverySession(string currentProfile)
        {
            RecoveryCandidate candidate = RecoverySelection;
            if (showRecoveryTrash.Checked || candidate?.RecoverAvailable != true || !recoverySummaries.TryGetValue(candidate.FolderPath, out RecoverySummary summary))
                return;

            string originalProfile = summary?.ProfileName;
            string launchProfile = string.Equals(currentProfile, originalProfile, StringComparison.OrdinalIgnoreCase)
                ? currentProfile
                : recoveryProfiles.GetByName(originalProfile)?.Name;
            if (launchProfile == null && MessageBox.Show(this,
                catalog.GetString("The original recording profile is unknown or unavailable. Recover using the current profile '{0}' instead? Different simulator settings may change the recovered run.", currentProfile),
                recoveryTab.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            SelectedRecoveryProfile = launchProfile ?? currentProfile;
            SelectedRecoveryCandidate = candidate;
            DialogResult = DialogResult.OK;
        }

        private Task ReloadRecoverySessionsAsync()
        {
            recoveryLoaded = false;
            return LoadRecoverySessionsAsync();
        }

        private async Task MoveSelectedRecoverySessionAsync()
        {
            RecoveryCandidate candidate = RecoverySelection;
            if (candidate == null || recoveryLoader != null || movingRecoverySession)
                return;
            string sessionName = Path.GetFileName(candidate.FolderPath);
            string selectedCheckpoint = checkpointList.SelectedIndex < 0 ? null : selectedRunCheckpoints[checkpointList.SelectedIndex].SavePath;
            bool restore = showRecoveryTrash.Checked;
            if (!restore && MessageBox.Show(this,
                catalog.GetString("Move this whole session to Recovery Trash? Manual saves remain available, but local journal replay is unavailable until you undelete the session."),
                recoveryTab.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            movingRecoverySession = true;
            showRecoveryTrash.Enabled = false;
            if (saveBindingSource.Current is SavePointModel currentSave)
                UpdateSaveReplayActions(currentSave);
            UpdateRecoverySelection();
            try
            {
                await Task.Run(() =>
                {
                    if (restore)
                        RecoverySessionTrash.RestoreFromTrash(RuntimeInfo.RecoveryFolder, sessionName);
                    else
                        RecoverySessionTrash.MoveToTrash(RuntimeInfo.RecoveryFolder, sessionName);
                }).ConfigureAwait(true);
                if (!IsDisposed && !Disposing)
                {
                    Task replayRefresh = manualSavesAvailable && !savePoints.IsDefault ? LoadLocalCheckpointReplayAsync(CancellationToken.None) : Task.CompletedTask;
                    await ReloadRecoverySessionsAsync().ConfigureAwait(true);
                    await replayRefresh.ConfigureAwait(true);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                Trace.TraceWarning($"Could not move recovery session '{candidate.FolderPath}': {error}");
                if (!IsDisposed && !Disposing)
                    MessageBox.Show(this, restore
                        ? catalog.GetString("Could not undelete this recovery session. The destination may already exist, or the session may be in use. Check the log for details.")
                        : catalog.GetString("Could not delete this recovery session. It may be in use or already in Recovery Trash. Check the log for details."),
                        recoveryTab.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                movingRecoverySession = false;
                if (!IsDisposed && !Disposing)
                {
                    showRecoveryTrash.Enabled = true;
                    UpdateRecoverySelection();
                    if (saveBindingSource.Current is SavePointModel selectedSave)
                        UpdateSaveReplayActions(selectedSave);
                    if (selectedCheckpoint != null && ReferenceEquals(candidate, RecoverySelection))
                    {
                        for (int index = 0; index < selectedRunCheckpoints.Length; index++)
                        {
                            if (string.Equals(selectedRunCheckpoints[index].SavePath, selectedCheckpoint, StringComparison.OrdinalIgnoreCase))
                            {
                                checkpointList.SelectedIndex = index;
                                break;
                            }
                        }
                    }
                }
            }
        }

        private async Task LoadRecoverySessionsAsync()
        {
            if (recoveryLoaded)
                return;
            recoveryLoaded = true;
            using (CancellationTokenSource loader = new CancellationTokenSource())
            {
                recoveryLoader = loader;
                CancellationToken token = loader.Token;
                bool showTrash = showRecoveryTrash.Checked;
                string folder = showTrash ? RecoverySessionTrash.TrashFolder(RuntimeInfo.RecoveryFolder) : RuntimeInfo.RecoveryFolder;
                showRecoveryTrash.Enabled = false;
                recoveryCandidates = [];
                recoverySummaries.Clear();
                linkedCheckpoints = null;
                ++checkpointCatalogVersion;
                RefreshRecoveryRows();
                recoveryStatus.Text = catalog.GetString("Loading recovery sessions…");
                try
                {
                    recoveryProfiles = await ((ProfileModel)null).GetProfiles(token).ConfigureAwait(true);
                    recoveryCandidates = await Task.Run(() => (showTrash ? RecoverySessionTrash.DiscoverDeletedSessions(RuntimeInfo.RecoveryFolder)
                        : RecoveryCatalog.DiscoverTimelineCandidates(folder))
                        .OrderByDescending(candidate => candidate.LastWriteUtc)
                        .ThenBy(candidate => candidate.FolderPath, StringComparer.Ordinal)
                        .ToImmutableArray(), token).ConfigureAwait(true);
                    token.ThrowIfCancellationRequested();
                    RefreshRecoveryRows();
                    foreach (RecoveryCandidate candidate in recoveryCandidates)
                    {
                        RecoverySummary summary = await Task.Run(() => RecoveryCatalog.ReadSummaryAsync(candidate, token), token).ConfigureAwait(true);
                        token.ThrowIfCancellationRequested();
                        recoverySummaries.Add(candidate.FolderPath, summary);
                        if (recoveryRows.TryGetValue(candidate.FolderPath, out ListViewItem item))
                        {
                            if (MatchesRecoveryFilters(summary))
                                PopulateRecoveryRow(item, candidate, summary);
                            else
                            {
                                item.Remove();
                                recoveryRows.Remove(candidate.FolderPath);
                            }
                        }
                        if (string.Equals(candidate.FolderPath, RecoverySelection?.FolderPath, StringComparison.Ordinal))
                            UpdateRecoverySelection();
                    }
                    recoveryStatus.Text = recoveryCandidates.IsEmpty
                        ? showTrash ? catalog.GetString("Recovery Trash is empty.")
                            : catalog.GetString("No recovery candidates were found. Active, incomplete, or incompatible sessions are not listed.")
                        : string.Empty;
                    if (!showTrash)
                        await RefreshLinkedCheckpointsAsync(token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Trace.TraceWarning($"Could not read recovery sessions in '{folder}': {error}");
                    if (!token.IsCancellationRequested)
                        recoveryStatus.Text = showTrash ? catalog.GetString("Could not read Recovery Trash. Check the log for details.")
                            : catalog.GetString("Could not read the recovery folder. Check the log for details.");
                }
                finally
                {
                    recoveryLoader = null;
                    if (!token.IsCancellationRequested)
                    {
                        showRecoveryTrash.Enabled = !movingRecoverySession;
                        UpdateRecoverySelection();
                    }
                }
            }
        }

        private int checkpointCatalogVersion;

        private async Task RefreshLinkedCheckpointsAsync(CancellationToken token)
        {
            if (showRecoveryTrash.Checked)
                return;
            int version = ++checkpointCatalogVersion;
            ImmutableArray<RecoveryCandidate> candidates = recoveryCandidates;
            try
            {
                ILookup<Guid, SaveTimelineCheckpoint> checkpoints = await Task.Run(() =>
                    SaveTimelineCatalog.DiscoverAsync(RuntimeInfo.UserDataFolder, candidates, includeDedicatedFolder: true, token), token).ConfigureAwait(true);
                if (!token.IsCancellationRequested && version == checkpointCatalogVersion)
                {
                    linkedCheckpoints = checkpoints;
                    UpdateCheckpointPicker(RecoverySelection);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Could not discover saved checkpoints: {error}");
                if (!token.IsCancellationRequested && version == checkpointCatalogVersion)
                {
                    linkedCheckpoints = null;
                    UpdateCheckpointPicker(RecoverySelection);
                    recoveryStatus.Text = catalog.GetString("Could not list saved checkpoints. You can still recover from the journal.");
                }
            }
        }

        private void RefreshRecoveryRows()
        {
            string selectedFolder = RecoverySelection?.FolderPath;
            recoverySessions.BeginUpdate();
            try
            {
                recoverySessions.Items.Clear();
                recoveryRows.Clear();
                foreach (RecoveryCandidate candidate in recoveryCandidates)
                {
                    _ = recoverySummaries.TryGetValue(candidate.FolderPath, out RecoverySummary summary);
                    if (!MatchesRecoveryFilters(summary))
                        continue;
                    ListViewItem item = new ListViewItem(new string[recoverySessions.Columns.Count]) { Tag = candidate };
                    PopulateRecoveryRow(item, candidate, summary);
                    recoveryRows.Add(candidate.FolderPath, item);
                    recoverySessions.Items.Add(item);
                    item.Selected = string.Equals(candidate.FolderPath, selectedFolder, StringComparison.Ordinal);
                }
            }
            finally
            {
                recoverySessions.EndUpdate();
            }
            UpdateRecoverySelection();
        }

        private bool MatchesRecoveryFilters(RecoverySummary summary) => summary == null
            || (summary.RouteName.Contains(recoveryRouteFilter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)
                && summary.ContentFolderName.Contains(recoveryFolderFilter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase));

        private void PopulateRecoveryRow(ListViewItem item, RecoveryCandidate candidate, RecoverySummary summary)
        {
            item.Text = summary?.ContentFolderName ?? catalog.GetString("Unknown content folder");
            item.SubItems[1].Text = summary?.RouteName ?? catalog.GetString("Unknown route");
            item.SubItems[2].Text = summary?.Mode switch
            {
                ActivityType.Activity => catalog.GetString("Activity"),
                ActivityType.ExploreActivity => catalog.GetString("Explore in Activity Mode"),
                ActivityType.Explorer => catalog.GetString("Explore"),
                _ => string.Empty,
            };
            item.SubItems[3].Text = summary?.PathName ?? string.Empty;
            item.SubItems[4].Text = summary?.ConsistName ?? string.Empty;
            item.SubItems[5].Text = candidate.LastWriteUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
        }

        private void UpdateRecoverySelection()
        {
            RecoveryCandidate candidate = RecoverySelection;
            RecoverySummary summary = null;
            if (candidate != null)
                recoverySummaries.TryGetValue(candidate.FolderPath, out summary);
            bool liveSelection = !showRecoveryTrash.Checked && !movingRecoverySession;
            moveRecoverySession.Enabled = candidate != null && recoveryLoader == null && !movingRecoverySession;
            recoverSession.Enabled = liveSelection && candidate?.RecoverAvailable == true && recoverySummaries.ContainsKey(candidate.FolderPath);
            continueSession.Enabled = liveSelection && summary?.Mode is ActivityType.Explorer or ActivityType.ExploreActivity
                && ResolveRecordingProfile(recoveryCurrentProfile) != null && RecoveryCatalog.ContinueAvailable(candidate);
            if (candidate == null)
                recoveryDetails.Text = string.Empty;
            else if (summary == null)
                recoveryDetails.Text = catalog.GetString("Session details unavailable. Folder: {0}", Path.GetFileName(candidate.FolderPath));
            else if (summary.Mode == ActivityType.Activity)
                recoveryDetails.Text = catalog.GetString("Recording profile: {0}. Activity start: {1:t} · {2} · {3}. Session: {4}",
                    summary.ProfileName ?? catalog.GetString("Unknown"), summary.StartTime,
                    summary.Season.GetLocalizedDescription(), summary.Weather.GetLocalizedDescription(), Path.GetFileName(candidate.FolderPath));
            else if (summary.Mode == ActivityType.ExploreActivity)
                recoveryDetails.Text = catalog.GetString("Recording profile: {0}. Explore in Activity Mode start: {1:t} · {2} · {3}. Session: {4}",
                    summary.ProfileName ?? catalog.GetString("Unknown"), summary.StartTime,
                    summary.Season.GetLocalizedDescription(), summary.Weather.GetLocalizedDescription(), Path.GetFileName(candidate.FolderPath));
            else
                recoveryDetails.Text = catalog.GetString("Recording profile: {0}. Explore start: {1:t} · {2} · {3}. Session: {4}",
                    summary.ProfileName ?? catalog.GetString("Unknown"), summary.StartTime,
                    summary.Season.GetLocalizedDescription(), summary.Weather.GetLocalizedDescription(), Path.GetFileName(candidate.FolderPath));
            UpdateCheckpointPicker(liveSelection ? candidate : null);
        }

        private void UpdateCheckpointPicker(RecoveryCandidate candidate)
        {
            selectedRunCheckpoints = linkedCheckpoints != null && candidate != null
                && Guid.TryParseExact(Path.GetFileName(candidate.FolderPath), "N", out Guid sessionId)
                ? [.. linkedCheckpoints[sessionId]] : [];

            checkpointList.Items.Clear();
            foreach (SaveTimelineCheckpoint checkpoint in selectedRunCheckpoints)
                checkpointList.Items.Add(Path.GetRelativePath(RuntimeInfo.UserDataFolder, checkpoint.SavePath));
            bool checkpointsAvailable = !selectedRunCheckpoints.IsEmpty;
            checkpointPanel.Visible = checkpointsAvailable;
            if (checkpointsAvailable)
                checkpointList.SelectedIndex = 0;
        }
    }
}