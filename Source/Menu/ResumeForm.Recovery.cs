using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Info;

using FreeTrainSimulator.Models.Recovery;
using FreeTrainSimulator.Models.SaveState;
using FreeTrainSimulator.Models.Settings;
using FreeTrainSimulator.Models.Shim;

namespace FreeTrainSimulator.Menu
{
    public partial class ResumeForm
    {
        private CancellationTokenSource recoveryLoader;
        private ImmutableArray<RecoveryCandidate> recoveryCandidates = ImmutableArray<RecoveryCandidate>.Empty;
        private readonly Dictionary<string, RecoverySummary> recoverySummaries = new(StringComparer.Ordinal);
        private readonly HashSet<string> continuableRuns = new(StringComparer.Ordinal);
        private ImmutableArray<ProfileModel> recoveryProfiles = ImmutableArray<ProfileModel>.Empty;
        private ILookup<Guid, SaveTimelineCheckpoint> linkedCheckpoints;
        private ImmutableDictionary<string, GameSaveHeader> browsableSaves = ImmutableDictionary<string, GameSaveHeader>.Empty;
        private ImmutableHashSet<string> portableBrowseReplays = ImmutableHashSet<string>.Empty;
        private ImmutableArray<SaveTimelineCheckpoint> selectedRunCheckpoints = [];
        private bool recoveryLoaded;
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
            recoveryTab.Text = catalog.GetString("Sessions and recovery");
            manualSavesUnavailable.Text = catalog.GetString("Select a route and scenario in the launcher to browse manual saves.");
            recoveryProfile.Text = catalog.GetString("Profile: {0}. Browse saved games and journal recordings by driving session.", profileName);
            recoveryFolderLabel.Text = recoveryFolderFilter.AccessibleName = catalog.GetString("Filter by content folder");
            recoveryRouteLabel.Text = recoveryRouteFilter.AccessibleName = catalog.GetString("Filter by route");
            recoveryScenarioLabel.Text = recoveryScenarioFilter.AccessibleName = catalog.GetString("Filter by activity, path, or mode");
            recoveryFolderColumn.Text = catalog.GetString("Content folder");
            recoveryRouteColumn.Text = catalog.GetString("Route");
            recoveryModeColumn.Text = catalog.GetString("Mode");
            recoveryPathColumn.Text = catalog.GetString("Activity or path");
            recoveryConsistColumn.Text = catalog.GetString("Consist");
            recoveryRecordedColumn.Text = catalog.GetString("Last updated");
            recoverySourceColumn.Text = catalog.GetString("Source");
            recoverSession.Text = catalog.GetString("Recover");
            continueSession.Text = catalog.GetString("Exact Continue");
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
            recoveryScenarioFilter.TextChanged += (_, _) => RefreshRecoveryRows();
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
                string path = selectedRunCheckpoints[checkpointList.SelectedIndex].SavePath;
                bool portable = RecoverySelection == null && portableBrowseReplays.Contains(path);
                string recordingProfile = portable ? null : ResolveRecordingProfile(currentProfile);
                if (!portable && recordingProfile == null)
                    return;
                if (!CheckpointFileAvailable(path))
                    return;
                SelectedReplayCheckpointPath = path;
                SelectedRecoveryProfile = recordingProfile;
                SelectedCheckpointPlayback = portable ? CheckpointPlayback.FromOrigin : CheckpointPlayback.Seek;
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
            bool portable = selected && RecoverySelection == null && portableBrowseReplays.Contains(selectedRunCheckpoints[index].SavePath);
            replayCheckpoint.Text = portable ? catalog.GetString("Replay from start") : catalog.GetString("Replay to checkpoint");
            replayCheckpoint.Enabled = portable || (selected && selectedRunCheckpoints[index].HasMarkerLink && ResolveRecordingProfile(currentProfile) != null);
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
            ? recoverySessions.SelectedItems[0].Tag as RecoveryCandidate : null;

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
                string folder = RuntimeInfo.SessionsFolder;
                recoveryCandidates = [];
                recoverySummaries.Clear();
                continuableRuns.Clear();
                linkedCheckpoints = null;
                ++checkpointCatalogVersion;
                RefreshRecoveryRows();
                recoveryStatus.Text = catalog.GetString("Loading recovery sessions…");
                try
                {
                    recoveryProfiles = await ((ProfileModel)null).GetProfiles(token).ConfigureAwait(true);
                    recoveryCandidates = await Task.Run(() => RecoveryCatalog.DiscoverTimelineCandidates(folder)
                        .OrderByDescending(candidate => candidate.LastWriteUtc)
                        .ThenBy(candidate => candidate.FolderPath, StringComparer.Ordinal)
                        .ToImmutableArray(), token).ConfigureAwait(true);
                    token.ThrowIfCancellationRequested();
                    foreach (RecoveryCandidate candidate in recoveryCandidates)
                    {
                        (RecoverySummary summary, bool canContinue) = await Task.Run(async () =>
                        {
                            RecoverySummary details = await RecoveryCatalog.ReadSummaryAsync(candidate, token).ConfigureAwait(false);
                            return (details, details?.Mode is ActivityType.Explorer or ActivityType.ExploreActivity && RecoveryCatalog.ContinueAvailable(candidate));
                        }, token).ConfigureAwait(true);
                        token.ThrowIfCancellationRequested();
                        recoverySummaries.Add(candidate.FolderPath, summary);
                        if (canContinue)
                            continuableRuns.Add(candidate.FolderPath);
                    }
                    recoveryStatus.Text = string.Empty;
                    await RefreshLinkedCheckpointsAsync(token).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    LogReadRecoverySessionsFailed(Logger, folder, error);
                    if (!token.IsCancellationRequested)
                    {
                        await RefreshLinkedCheckpointsAsync(token).ConfigureAwait(true);
                        if (!token.IsCancellationRequested)
                            recoveryStatus.Text = catalog.GetString("Could not read the recovery folder. Check the log for details.");
                    }
                }
                finally
                {
                    recoveryLoader = null;
                    if (!token.IsCancellationRequested)
                        UpdateRecoverySelection();
                }
            }
        }

        private int checkpointCatalogVersion;

        private async Task RefreshLinkedCheckpointsAsync(CancellationToken token)
        {
            int version = ++checkpointCatalogVersion;
            ImmutableArray<RecoveryCandidate> candidates = recoveryCandidates;
            try
            {
                (ImmutableDictionary<string, GameSaveHeader> saves, ILookup<Guid, SaveTimelineCheckpoint> checkpoints, ImmutableHashSet<string> portable) = await Task.Run(async () =>
                {
                    ImmutableDictionary<string, GameSaveHeader> headers = await SaveBrowseCatalog.DiscoverAsync(RuntimeInfo.UserDataFolder, token).ConfigureAwait(false);
                    ILookup<Guid, SaveTimelineCheckpoint> links = await SaveTimelineCatalog.DiscoverAsync(RuntimeInfo.UserDataFolder, candidates, includeDedicatedFolder: true, token).ConfigureAwait(false);
                    ImmutableHashSet<string>.Builder portablePaths = ImmutableHashSet.CreateBuilder<string>(StringComparer.OrdinalIgnoreCase);
                    foreach ((string path, GameSaveHeader header) in headers)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!header.MultiplayerGame && header.ImportedFolderName == null && HasPortableReplay(path, header.DrivingSession?.Mode))
                            portablePaths.Add(path);
                    }
                    return (headers, links, portablePaths.ToImmutable());
                }, token).ConfigureAwait(true);
                if (!token.IsCancellationRequested && version == checkpointCatalogVersion)
                {
                    browsableSaves = saves;
                    portableBrowseReplays = portable;
                    linkedCheckpoints = checkpoints;
                    RefreshRecoveryRows();
                    recoveryStatus.Text = candidates.IsEmpty && saves.IsEmpty ? catalog.GetString("No saved games or journal recordings were found.") : string.Empty;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                LogDiscoverSavedCheckpointsFailed(Logger, error);
                if (!token.IsCancellationRequested && version == checkpointCatalogVersion)
                {
                    linkedCheckpoints = null;
                    RefreshRecoveryRows();
                    recoveryStatus.Text = catalog.GetString("Could not list saved checkpoints. You can still recover from the journal.");
                }
            }
        }

        private void RefreshRecoveryRows()
        {
            string selectedKey = recoverySessions.SelectedItems.Count == 1 ? recoverySessions.SelectedItems[0].Name : null;
            recoverySessions.BeginUpdate();
            try
            {
                recoverySessions.Items.Clear();
                recoverySessions.Groups.Clear();
                Dictionary<Guid, ListViewGroup> groups = new Dictionary<Guid, ListViewGroup>();
                HashSet<string> attachedSaves = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (RecoveryCandidate candidate in recoveryCandidates)
                {
                    _ = recoverySummaries.TryGetValue(candidate.FolderPath, out RecoverySummary summary);
                    DrivingSessionMetadata session = summary?.DrivingSession;
                    if (!MatchesRecoveryFilters(session, summary, null))
                        continue;
                    attachedSaves.UnionWith(GetRunCheckpoints(candidate).Select(checkpoint => checkpoint.SavePath));
                    ListViewItem item = new ListViewItem(new string[recoverySessions.Columns.Count]) { Tag = candidate, Name = candidate.FolderPath };
                    PopulateRecoveryRow(item, candidate, summary);
                    AddSessionRow(item, session, groups, selectedKey);
                }

                foreach (IGrouping<(string Session, string Folder), KeyValuePair<string, GameSaveHeader>> group in browsableSaves
                    .Where(save => !save.Value.MultiplayerGame && !attachedSaves.Contains(save.Key)
                        && MatchesRecoveryFilters(save.Value.DrivingSession, null, save.Value))
                    .OrderByDescending(save => save.Value.RealSaveTime)
                    .ThenBy(save => save.Key, StringComparer.OrdinalIgnoreCase)
                    .GroupBy(save => (save.Value.DrivingSession?.SessionId is Guid id && id != Guid.Empty ? id.ToString("N") : save.Key,
                        save.Value.ImportedFolderName ?? save.Value.DrivingSession?.FolderName)))
                {
                    GameSaveHeader header = group.First().Value;
                    DrivingSessionMetadata session = header.DrivingSession;
                    ListViewItem item = new ListViewItem([
                        group.Key.Folder ?? catalog.GetString("Unknown content folder"),
                        session?.RouteId ?? header.Route ?? catalog.GetString("Unknown route"),
                        GetModeLabel(session?.Mode), session?.ScenarioId ?? header.Path ?? string.Empty,
                        string.Empty, header.RealSaveTime.ToLocalTime().ToString("g", CultureInfo.CurrentCulture), catalog.GetString("Saved games")])
                    {
                        Name = group.First().Key,
                        Tag = group.Select(save => new SaveTimelineCheckpoint { SavePath = save.Key, HasMarkerLink = false }).ToImmutableArray(),
                    };
                    AddSessionRow(item, session, groups, selectedKey);
                }
            }
            finally
            {
                recoverySessions.EndUpdate();
            }
            UpdateRecoverySelection();
        }

        private void AddSessionRow(ListViewItem item, DrivingSessionMetadata session, Dictionary<Guid, ListViewGroup> groups, string selectedKey)
        {
            Guid id = session?.SessionId ?? Guid.Empty;
            if (!groups.TryGetValue(id, out ListViewGroup group))
            {
                group = new ListViewGroup(id == Guid.Empty ? catalog.GetString("Driving session unknown")
                    : catalog.GetString("Driving session: {0}", id.ToString("N")));
                groups.Add(id, group);
                recoverySessions.Groups.Add(group);
            }
            item.Group = group;
            recoverySessions.Items.Add(item);
            item.Selected = string.Equals(item.Name, selectedKey, StringComparison.Ordinal);
        }

        private bool MatchesRecoveryFilters(DrivingSessionMetadata session, RecoverySummary summary, GameSaveHeader save)
        {
            string folder = recoveryFolderFilter.Text.Trim();
            string route = recoveryRouteFilter.Text.Trim();
            string scenario = recoveryScenarioFilter.Text.Trim();
            return (folder.Length == 0 || ContainsFilter(save?.ImportedFolderName ?? session?.FolderName ?? summary?.ContentFolderName, folder))
                && (route.Length == 0 || ContainsFilter(session?.RouteId, route) || ContainsFilter(summary?.RouteName ?? save?.Route, route))
                && (scenario.Length == 0 || ContainsFilter(session?.ScenarioId, scenario) || ContainsFilter(summary?.PathName ?? save?.Path, scenario)
                    || ContainsFilter(GetModeLabel(session?.Mode ?? summary?.Mode), scenario));
        }

        private static bool ContainsFilter(string value, string filter) => value?.Contains(filter, StringComparison.CurrentCultureIgnoreCase) == true;

        private string GetModeLabel(ActivityType? mode) => mode switch
        {
            ActivityType.Activity => catalog.GetString("Activity"),
            ActivityType.ExploreActivity => catalog.GetString("Explore in Activity Mode"),
            ActivityType.Explorer => catalog.GetString("Explore"),
            ActivityType.TimeTable => catalog.GetString("Timetable"),
            _ => string.Empty,
        };

        private void PopulateRecoveryRow(ListViewItem item, RecoveryCandidate candidate, RecoverySummary summary)
        {
            item.Text = summary?.ContentFolderName ?? catalog.GetString("Unknown content folder");
            item.SubItems[1].Text = summary?.RouteName ?? catalog.GetString("Unknown route");
            item.SubItems[2].Text = GetModeLabel(summary?.Mode);
            item.SubItems[3].Text = summary?.PathName ?? summary?.DrivingSession?.ScenarioId ?? string.Empty;
            item.SubItems[4].Text = summary?.ConsistName ?? string.Empty;
            item.SubItems[5].Text = candidate.LastWriteUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
            item.SubItems[6].Text = catalog.GetString("Journal recording");
        }

        private void UpdateRecoverySelection()
        {
            RecoveryCandidate candidate = RecoverySelection;
            RecoverySummary summary = null;
            if (candidate != null)
                recoverySummaries.TryGetValue(candidate.FolderPath, out summary);
            recoverSession.Enabled = candidate?.RecoverAvailable == true && recoverySummaries.ContainsKey(candidate.FolderPath);
            continueSession.Enabled = summary?.Mode is ActivityType.Explorer or ActivityType.ExploreActivity
                && ResolveRecordingProfile(recoveryCurrentProfile) != null && continuableRuns.Contains(candidate.FolderPath);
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
            UpdateCheckpointPicker(candidate);
        }

        private ImmutableArray<SaveTimelineCheckpoint> GetRunCheckpoints(RecoveryCandidate candidate)
        {
            if (linkedCheckpoints == null || candidate == null || !Guid.TryParseExact(Path.GetFileName(candidate.FolderPath), "N", out Guid runId))
                return [];

            _ = recoverySummaries.TryGetValue(candidate.FolderPath, out RecoverySummary summary);
            return [.. linkedCheckpoints[runId].Where(checkpoint => browsableSaves.TryGetValue(checkpoint.SavePath, out GameSaveHeader save)
                && !save.MultiplayerGame && save.ImportedFolderName == null
                && (save.DrivingSession == null || save.DrivingSession.SessionId == summary?.DrivingSession?.SessionId))];
        }

        private void UpdateCheckpointPicker(RecoveryCandidate candidate)
        {
            selectedRunCheckpoints = recoverySessions.SelectedItems.Count == 1
                && recoverySessions.SelectedItems[0].Tag is ImmutableArray<SaveTimelineCheckpoint> saves
                ? saves : GetRunCheckpoints(candidate);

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