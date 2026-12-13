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
        private TableLayoutPanel checkpointPanel;
        private ComboBox checkpointList;
        private Button resumeCheckpoint;
        private Button replayCheckpoint;
        private ImmutableArray<SaveTimelineCheckpoint> selectedRunCheckpoints = [];
        private bool recoveryLoaded;

        internal RecoveryCandidate SelectedRecoveryCandidate { get; private set; }
        internal string SelectedRecoveryProfile { get; private set; }
        internal string SelectedLinkedSavePath { get; private set; }
        internal string SelectedReplayCheckpointPath { get; private set; }

        private void ConfigureRecoveryTab(string profileName)
        {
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
            Label label = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Text = catalog.GetString("Saved checkpoints") };
            checkpointList = new ComboBox { AccessibleName = label.Text, Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList };
            resumeCheckpoint = new Button { AutoSize = true, Text = catalog.GetString("Resume saved checkpoint"), Enabled = false };
            replayCheckpoint = new Button { AutoSize = true, Text = catalog.GetString("Replay to checkpoint"), Enabled = false };
            checkpointPanel = new TableLayoutPanel { AutoSize = true, ColumnCount = 4, RowCount = 1, Dock = DockStyle.Fill, Visible = false };
            checkpointPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            checkpointPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            checkpointPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            checkpointPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            checkpointPanel.Controls.Add(label, 0, 0);
            checkpointPanel.Controls.Add(checkpointList, 1, 0);
            checkpointPanel.Controls.Add(resumeCheckpoint, 2, 0);
            checkpointPanel.Controls.Add(replayCheckpoint, 3, 0);

            recoveryLayout.RowCount++;
            recoveryLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            recoveryLayout.SetRow(recoverSession, 7);
            recoveryLayout.Controls.Add(checkpointPanel, 0, 6);
            recoveryLayout.SetColumnSpan(checkpointPanel, 2);
            checkpointPanel.TabIndex = recoverSession.TabIndex;
            recoverSession.TabIndex++;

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
                SelectedReplayCheckpointPath = selectedRunCheckpoints[checkpointList.SelectedIndex].SavePath;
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
            if (!File.Exists(path))
            {
                MessageBox.Show(this, catalog.GetString("Could not open the saved checkpoint '{0}'.", Path.GetFileName(path)),
                    recoveryTab.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            SelectedLinkedSavePath = path;
            DialogResult = DialogResult.OK;
        }

        private RecoveryCandidate RecoverySelection => recoverySessions.SelectedItems.Count == 1
            ? (RecoveryCandidate)recoverySessions.SelectedItems[0].Tag : null;

        private void SelectRecoverySession(string currentProfile)
        {
            RecoveryCandidate candidate = RecoverySelection;
            if (candidate?.RecoverAvailable != true || !recoverySummaries.TryGetValue(candidate.FolderPath, out RecoverySummary summary))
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

        private async Task LoadRecoverySessionsAsync()
        {
            if (recoveryLoaded)
                return;
            recoveryLoaded = true;
            using (CancellationTokenSource loader = new CancellationTokenSource())
            {
                recoveryLoader = loader;
                CancellationToken token = loader.Token;
                recoveryStatus.Text = catalog.GetString("Loading recovery sessions…");
                try
                {
                    recoveryProfiles = await ((ProfileModel)null).GetProfiles(token).ConfigureAwait(true);
                    recoveryCandidates = await Task.Run(() => RecoveryCatalog.DiscoverTimelineCandidates(RuntimeInfo.RecoveryFolder)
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
                        ? catalog.GetString("No recovery candidates were found. Active, incomplete, or incompatible sessions are not listed.")
                        : string.Empty;
                    try
                    {
                        linkedCheckpoints = await Task.Run(() => SaveTimelineCatalog.DiscoverAsync(RuntimeInfo.UserDataFolder, recoveryCandidates, token), token).ConfigureAwait(true);
                        token.ThrowIfCancellationRequested();
                        UpdateCheckpointPicker(RecoverySelection);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Trace.TraceWarning($"Could not discover saved checkpoints: {error}");
                        if (!token.IsCancellationRequested)
                            recoveryStatus.Text = catalog.GetString("Could not list saved checkpoints. You can still recover from the journal.");
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Could not read recovery sessions in '{RuntimeInfo.RecoveryFolder}': {error}");
                    if (!token.IsCancellationRequested)
                        recoveryStatus.Text = catalog.GetString("Could not read the recovery folder. Check the log for details.");
                }
                finally
                {
                    recoveryLoader = null;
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
            item.SubItems[2].Text = summary == null ? string.Empty : catalog.GetString("Explore");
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
            recoverSession.Enabled = candidate?.RecoverAvailable == true && recoverySummaries.ContainsKey(candidate.FolderPath);
            if (candidate == null)
                recoveryDetails.Text = string.Empty;
            else if (summary == null)
                recoveryDetails.Text = catalog.GetString("Session details unavailable. Folder: {0}", Path.GetFileName(candidate.FolderPath));
            else
                recoveryDetails.Text = catalog.GetString("Recording profile: {0}. Explore start: {1:t} · {2} · {3}. Session: {4}",
                    summary.ProfileName ?? catalog.GetString("Unknown"), summary.StartTime,
                    summary.Season.GetLocalizedDescription(), summary.Weather.GetLocalizedDescription(), Path.GetFileName(candidate.FolderPath));
            UpdateCheckpointPicker(candidate);
        }

        private void UpdateCheckpointPicker(RecoveryCandidate candidate)
        {
            selectedRunCheckpoints = linkedCheckpoints != null && candidate != null
                && Guid.TryParseExact(Path.GetFileName(candidate.FolderPath), "N", out Guid sessionId)
                ? [.. linkedCheckpoints[sessionId]] : [];

            checkpointList.Items.Clear();
            foreach (SaveTimelineCheckpoint checkpoint in selectedRunCheckpoints)
                checkpointList.Items.Add(Path.GetFileNameWithoutExtension(checkpoint.SavePath));
            bool checkpointsAvailable = !selectedRunCheckpoints.IsEmpty;
            checkpointPanel.Visible = checkpointsAvailable;
            if (checkpointsAvailable)
                checkpointList.SelectedIndex = 0;
        }
    }
}