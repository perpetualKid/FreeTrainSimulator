using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.Hosting;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.PopupWindows;

using GetText;
using Microsoft.Extensions.Logging;

using DrawingColor = System.Drawing.Color;

namespace FreeTrainSimulator.Toolbox.ToolWindows
{
    /// <summary>
    /// Hosted-mode bridge exposing the train-path editor as a dockable WPF tool window. Mirrors the legacy
    /// <c>TrainPathWindow</c> popup: it lists the route's available paths, shows the currently edited path's
    /// nodes and metadata, and lets the user select a path or highlight a node on the map.
    /// <para>
    /// Like the other read-only info bridges it uses a pull/snapshot model: <see cref="RefreshSnapshot"/>
    /// rebuilds an immutable <see cref="TrainPathSnapshot"/> on the game thread and the WPF view model reads
    /// the latest snapshot lock-free through <see cref="CaptureSnapshot"/>. Path selection and node highlight
    /// mutate game-thread state, so they are marshaled back onto the game thread via the supplied invoker
    /// (mirroring <see cref="HostedToolboxMenu"/>).
    /// </para>
    /// </summary>
    internal sealed partial class TrainPathToolWindow : IToolboxToolWindow
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(TrainPathToolWindow));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogPreviewFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Saved-path composition is not available in this host.")]
        private static partial void LogSavedPathCompositionUnavailable(ILogger logger);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogCompositionFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogCombineFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogStartAnchorPlacementFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogNewPathEditorUnavailable(ILogger logger, string reason);

        [LoggerMessage(EventId = 7, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogBeginStartAnchorPlacementFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Unsupported path node action {Action}.")]
        private static partial void LogUnsupportedPathNodeAction(ILogger logger, MapContextMenuAction action);

        [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "{Reason}")]
        private static partial void LogEditorCommandFailed(ILogger logger, string reason);

        private readonly Func<PathEditor> pathEditorAccessor;
        private readonly Func<ITrainPathToolingContext> toolingContextAccessor;
        private readonly Action<Action> gameThreadInvoker;
        private readonly Action createPathAction;
        private readonly Action savePathAction;
        private readonly Action<PathModelHeader> loadPathAction;
        private readonly Action unloadPathAction;
        private readonly Action activateMapInputAction;
        private readonly Func<Action<ImmutableArray<PathModelHeader>>, Task<bool>> validateAllPaths;
        private readonly Func<string, bool, Task> setComparisonAsync;
        private readonly Func<TrainPathCompositionSourceRow, bool, Task> setCompositionAsync;
        private readonly Func<bool, Task> combinePathsAsync;
        private readonly Func<long, int, PathCombinationAction, Task> selectPathCombinationAsync;
        private ImmutableArray<TrainPathCombinationRow> cachedCombinationCandidates = ImmutableArray<TrainPathCombinationRow>.Empty;
        private long combineStateVersion;
        private int previewedCombinationIndex = -1;
        private ImmutableArray<TrainPathCompositionSourceRow> cachedCompositionSources = ImmutableArray<TrainPathCompositionSourceRow>.Empty;
        private bool isAppendingSavedPath;
        private ImmutableArray<TrainPathComparisonRow> cachedComparisons = ImmutableArray<TrainPathComparisonRow>.Empty;
        private bool isCombiningPaths;
        private volatile TrainPathSnapshot snapshot = TrainPathSnapshot.Empty;
        private volatile bool active;
        private TrainPathSnapshot displayedCommandSnapshot;
        private volatile int displayedCommandThreadId;

        private ImmutableArray<PathModelHeader> cachedPaths = ImmutableArray<PathModelHeader>.Empty;
        private readonly Dictionary<string, TransientPathDraft> transientPaths = new Dictionary<string, TransientPathDraft>(StringComparer.OrdinalIgnoreCase);
        private string lastPathId;
        private int lastNodeCount = -1;
        private int snapshotVersion;
        private int lastSnapshotVersion = -1;
        private PathPersistenceValidationResult blockedSaveValidation;
        private PathModel blockedSaveSourceModel;
        private int blockedSaveFeedbackVersion;
        private string commandResultMessage;
        private bool commandResultIsWarning;
        private int commandResultVersion;

        internal TrainPathToolWindow(Func<PathEditor> pathEditorAccessor, Func<ITrainPathToolingContext> toolingContextAccessor,
            Action<Action> gameThreadInvoker, Action createPathAction, Action savePathAction, Action<PathModelHeader> loadPathAction,
            Action unloadPathAction, Action activateMapInputAction)
            : this(pathEditorAccessor, toolingContextAccessor, gameThreadInvoker, createPathAction, savePathAction, loadPathAction,
                  unloadPathAction, activateMapInputAction, null)
        {
        }

        internal TrainPathToolWindow(Func<PathEditor> pathEditorAccessor, Func<ITrainPathToolingContext> toolingContextAccessor,
            Action<Action> gameThreadInvoker, Action createPathAction, Action savePathAction, Action<PathModelHeader> loadPathAction,
            Action unloadPathAction, Action activateMapInputAction, Func<Action<ImmutableArray<PathModelHeader>>, Task<bool>> validateAllPaths)
            : this(pathEditorAccessor, toolingContextAccessor, gameThreadInvoker, createPathAction, savePathAction, loadPathAction,
                  unloadPathAction, activateMapInputAction, validateAllPaths, null)
        {
        }

        internal TrainPathToolWindow(Func<PathEditor> pathEditorAccessor, Func<ITrainPathToolingContext> toolingContextAccessor,
            Action<Action> gameThreadInvoker, Action createPathAction, Action savePathAction, Action<PathModelHeader> loadPathAction,
            Action unloadPathAction, Action activateMapInputAction, Func<Action<ImmutableArray<PathModelHeader>>, Task<bool>> validateAllPaths,
            Func<string, bool, Task> setComparisonAsync)
            : this(pathEditorAccessor, toolingContextAccessor, gameThreadInvoker, createPathAction, savePathAction, loadPathAction,
                  unloadPathAction, activateMapInputAction, validateAllPaths, setComparisonAsync, null)
        {
        }

        internal TrainPathToolWindow(Func<PathEditor> pathEditorAccessor, Func<ITrainPathToolingContext> toolingContextAccessor,
            Action<Action> gameThreadInvoker, Action createPathAction, Action savePathAction, Action<PathModelHeader> loadPathAction,
            Action unloadPathAction, Action activateMapInputAction, Func<Action<ImmutableArray<PathModelHeader>>, Task<bool>> validateAllPaths,
            Func<string, bool, Task> setComparisonAsync, Func<TrainPathCompositionSourceRow, bool, Task> setCompositionAsync)
            : this(pathEditorAccessor, toolingContextAccessor, gameThreadInvoker, createPathAction, savePathAction, loadPathAction,
                  unloadPathAction, activateMapInputAction, validateAllPaths, setComparisonAsync, setCompositionAsync, null)
        {
        }

        internal TrainPathToolWindow(Func<PathEditor> pathEditorAccessor, Func<ITrainPathToolingContext> toolingContextAccessor,
            Action<Action> gameThreadInvoker, Action createPathAction, Action savePathAction, Action<PathModelHeader> loadPathAction,
            Action unloadPathAction, Action activateMapInputAction, Func<Action<ImmutableArray<PathModelHeader>>, Task<bool>> validateAllPaths,
            Func<string, bool, Task> setComparisonAsync, Func<TrainPathCompositionSourceRow, bool, Task> setCompositionAsync,
            Func<bool, Task> combinePathsAsync)
            : this(pathEditorAccessor, toolingContextAccessor, gameThreadInvoker, createPathAction, savePathAction, loadPathAction,
                  unloadPathAction, activateMapInputAction, validateAllPaths, setComparisonAsync, setCompositionAsync, combinePathsAsync, null)
        {
        }

        internal TrainPathToolWindow(Func<PathEditor> pathEditorAccessor, Func<ITrainPathToolingContext> toolingContextAccessor,
            Action<Action> gameThreadInvoker, Action createPathAction, Action savePathAction, Action<PathModelHeader> loadPathAction,
            Action unloadPathAction, Action activateMapInputAction, Func<Action<ImmutableArray<PathModelHeader>>, Task<bool>> validateAllPaths,
            Func<string, bool, Task> setComparisonAsync, Func<TrainPathCompositionSourceRow, bool, Task> setCompositionAsync,
            Func<bool, Task> combinePathsAsync, Func<long, int, PathCombinationAction, Task> selectPathCombinationAsync)
        {
            this.pathEditorAccessor = pathEditorAccessor ?? throw new ArgumentNullException(nameof(pathEditorAccessor));
            this.toolingContextAccessor = toolingContextAccessor ?? throw new ArgumentNullException(nameof(toolingContextAccessor));
            this.gameThreadInvoker = gameThreadInvoker ?? throw new ArgumentNullException(nameof(gameThreadInvoker));
            this.createPathAction = createPathAction ?? throw new ArgumentNullException(nameof(createPathAction));
            this.savePathAction = savePathAction ?? throw new ArgumentNullException(nameof(savePathAction));
            this.loadPathAction = loadPathAction ?? throw new ArgumentNullException(nameof(loadPathAction));
            this.unloadPathAction = unloadPathAction ?? throw new ArgumentNullException(nameof(unloadPathAction));
            this.activateMapInputAction = activateMapInputAction ?? throw new ArgumentNullException(nameof(activateMapInputAction));
            this.validateAllPaths = validateAllPaths ?? ValidateAllPathsCore;
            this.setComparisonAsync = setComparisonAsync;
            this.setCompositionAsync = setCompositionAsync;
            this.combinePathsAsync = combinePathsAsync;
            this.selectPathCombinationAsync = selectPathCombinationAsync;
        }

        public ToolboxWindowType WindowType => ToolboxWindowType.TrainPathWindow;

        public string Title => "Path Editor";

        internal bool HasUnsavedPathChanges => pathEditorAccessor()?.HasUnsavedChanges == true || transientPaths.Count > 0;

        public bool Active
        {
            get => active;
            set => active = value;
        }

        public ToolWindowSnapshot CaptureSnapshot() => ToolWindowSnapshot.Empty;

        /// <summary>Captures the latest train-path snapshot. Safe to call from the WPF UI thread.</summary>
        internal TrainPathSnapshot CaptureTrainPathSnapshot() => snapshot;

        /// <summary>
        /// Rebuilds the immutable snapshot from the current path editor. Must be called on the game thread; a
        /// no-op while the pane is hidden.
        /// </summary>
        internal void RefreshSnapshot()
        {
            if (!Active)
                return;

            PathEditor pathEditor = pathEditorAccessor();
            if (pathEditor?.IsStopped == true)
                pathEditor = null;
            long pathLifetime = pathEditor?.PathLifetime ?? 0;
            PathEditorMenuRequest nodeMenuOwnership = snapshot.NodeMenuOwnership.IsCurrent(pathEditor)
                ? snapshot.NodeMenuOwnership : PathEditorMenuRequest.Capture(pathEditor);
            bool canCombineSelectedPaths = combinePathsAsync != null
                && !isCombiningPaths && !isAppendingSavedPath && pathEditor?.CanCombinePaths != false
                && cachedComparisons.Count(row => row.IsSelected) == 2
                && cachedComparisons.Where(row => row.IsSelected).All(row => !row.IsLoading && row.Error == null);
            if (pathEditor == null)
            {
                ClearBlockedSaveFeedback();

                // No edit session is active, but the available-paths list (and its validation markers) must
                // still be shown and refreshed, e.g. after loading a route or running "Validate All". The path
                // list only changes when UpdatePaths/InvalidatePaths bump snapshotVersion, so rebuild the
                // paths-only snapshot only then; otherwise this branch runs every frame and must stay idle to
                // avoid per-frame allocations.
                int pathsSnapshotVersion = snapshotVersion;
                bool snapshotIsPathsOnly = snapshot.SelectedPathId == null
                    && snapshot.PathEditorOwner == null
                    && snapshot.Nodes.IsEmpty
                    && snapshot.Metadata.IsEmpty
                    && !snapshot.CanUndo
                    && !snapshot.CanRedo
                    && !snapshot.CanSnapToTrack
                    && !snapshot.CanReversePath
                    && !snapshot.CanCancelMoveNode
                    && !snapshot.CanCommitMoveNode
                    && !snapshot.CanSetSelectedWaitPoint
                    && !snapshot.CanClearSelectedWaitPoint
                    && !snapshot.CanSetSelectedReversalPoint
                    && !snapshot.CanClearSelectedReversalPoint
                    && !snapshot.CanCancelPathInteraction
                    && !snapshot.HasPendingAmbiguousSpanCommit
                    && snapshot.PreviewedRouteCandidateFromNodeIndex == -1
                    && snapshot.PreviewedRouteCandidateIndex == -1
                    && !snapshot.HasPendingPassingBranchCandidate
                    && snapshot.PassingBranchPhase == PassingBranchAuthoringPhase.Idle
                    && !snapshot.CanContinuePath
                    && !snapshot.CanCommitPlacement;
                if (snapshotIsPathsOnly && pathsSnapshotVersion == lastSnapshotVersion
                    && canCombineSelectedPaths == snapshot.CanCombineSelectedPaths && isCombiningPaths == snapshot.IsCombiningPaths)
                    return;

                lastPathId = null;
                lastNodeCount = 0;
                lastSnapshotVersion = pathsSnapshotVersion;
                snapshot = TrainPathSnapshot.Empty with
                {
                    Paths = BuildPaths(null),
                    Comparisons = cachedComparisons,
                    CompositionSources = cachedCompositionSources,
                    IsAppendingSavedPath = isAppendingSavedPath,
                    CanCombineSelectedPaths = canCombineSelectedPaths,
                    IsCombiningPaths = isCombiningPaths,
                    CombineRequestVersion = combineStateVersion,
                    CombinationCandidates = cachedCombinationCandidates,
                    PreviewedCombinationIndex = previewedCombinationIndex,
                    CommandResultMessage = commandResultMessage,
                    CommandResultIsWarning = commandResultIsWarning,
                    CommandResultVersion = commandResultVersion,
                };
                return;
            }

            TrainPathBase authoredPath = pathEditor.TrainPath;
            PathModel editorPathModel = pathEditor.TryCaptureCurrentPathModel() ?? authoredPath?.PathModel;
            if (blockedSaveValidation != null && !ReferenceEquals(blockedSaveSourceModel, editorPathModel))
                ClearBlockedSaveFeedback();

            PathModel currentPathModel = NormalizeTransientPathModel(editorPathModel);
            ImmutableArray<TrainPathListRow> paths = BuildPaths(currentPathModel);
            bool isRepairMode = pathEditor.IsRepairMode;
            string selectedPathId = currentPathModel?.Id;
            int nodeCount = isRepairMode ? currentPathModel?.PathNodes.Length ?? 0 : authoredPath?.PathPoints.Count ?? 0;
            int selectedNodeIndex = pathEditor.SelectedAuthoredNodeIndex;
            bool canUndo = pathEditor.CanUndo;
            bool canRedo = pathEditor.CanRedo;
            bool canSnapToTrack = pathEditor.CanSnapToTrack;
            bool canReversePath = pathEditor.CanReversePath;
            bool canAppendSavedPath = setCompositionAsync != null && pathEditor.CanAppendSavedPath && !isAppendingSavedPath;
            bool canCancelMoveNode = pathEditor.IsMovingNode;
            bool canCommitMoveNode = pathEditor.CanCommitMoveNode;
            PathEditorPlacementMode placementMode = pathEditor.PlacementMode;
            bool canCancelPathInteraction = pathEditor.CanCancelPathInteraction;
            bool canSavePath = authoredPath != null && pathEditor.HasUnsavedChanges && !pathEditor.IsSaveInProgress
                && !canCancelPathInteraction;
            bool canCommitPlacement = pathEditor.CanCommitPlacement;
            bool canPlaceStartAnchor = pathEditor.CanPlaceStartAnchor;
            bool canPlaceEndAnchor = pathEditor.CanPlaceEndAnchor;
            bool canMoveSelectedNode = pathEditor.CanMoveNode(selectedNodeIndex);
            bool canRepairSelectedNode = pathEditor.CanRepairNode(selectedNodeIndex);
            bool canRemoveSelectedViaPoint = pathEditor.CanRemoveViaPoint(selectedNodeIndex);
            bool canSetSelectedWaitPoint = pathEditor.CanSetWaitPoint(selectedNodeIndex);
            bool canClearSelectedWaitPoint = pathEditor.CanClearWaitPoint(selectedNodeIndex);
            bool canSetSelectedReversalPoint = pathEditor.CanSetReversalPoint(selectedNodeIndex);
            bool canClearSelectedReversalPoint = pathEditor.CanClearReversalPoint(selectedNodeIndex);
            bool canCancelNewPath = pathEditor.IsNewPath;
            bool isBuildingRoute = pathEditor.IsBuildingRoute;
            bool canContinuePath = pathEditor.CanContinuePath;
            bool canFinishPath = pathEditor.CanFinishPath;
            bool canBeginPassingBranch = pathEditor.CanBeginPassingBranch(selectedNodeIndex);
            bool canCompletePassingBranch = pathEditor.CanCompletePassingBranch(selectedNodeIndex);
            bool canRejoinPassingBranchWithVia = pathEditor.CanRejoinPassingBranchWithVia(selectedNodeIndex);
            long passingBranchInteractionRevision = pathEditor.PassingBranchInteractionRevision;
            bool canCancelPassingBranch = pathEditor.CanCancelPassingBranch;
            bool canRemovePassingBranch = pathEditor.CanRemovePassingBranch(selectedNodeIndex);
            bool hasPendingPassingBranchCandidate = pathEditor.HasPendingPassingBranchCandidate;
            PassingBranchAuthoringPhase passingBranchPhase = pathEditor.PassingBranchPhase;
            bool hasPendingAmbiguousSpanCommit = pathEditor.HasPendingAmbiguousSpanCommit;
            int previewedRouteCandidateFromNodeIndex = pathEditor.PreviewedRouteCandidateFromNodeIndex;
            int previewedRouteCandidateIndex = pathEditor.PreviewedRouteCandidateIndex;

            int currentSnapshotVersion = snapshotVersion;

            // Only rebuild the heavier node/metadata content when the selected path, node count, path list, or
            // editor version changed.
            if (snapshot != TrainPathSnapshot.Empty
                && ReferenceEquals(nodeMenuOwnership, snapshot.NodeMenuOwnership)
                && ReferenceEquals(pathEditor, snapshot.PathEditorOwner)
                && pathLifetime == snapshot.PathLifetime
                && string.Equals(selectedPathId, lastPathId, StringComparison.Ordinal)
                && nodeCount == lastNodeCount
                && selectedNodeIndex == snapshot.SelectedNodeIndex
                && currentSnapshotVersion == lastSnapshotVersion
                && canUndo == snapshot.CanUndo
                && canRedo == snapshot.CanRedo
                && canSavePath == snapshot.CanSavePath
                && canSnapToTrack == snapshot.CanSnapToTrack
                && canReversePath == snapshot.CanReversePath
                && canAppendSavedPath == snapshot.CanAppendSavedPath
                && isAppendingSavedPath == snapshot.IsAppendingSavedPath
                && canCombineSelectedPaths == snapshot.CanCombineSelectedPaths
                && isCombiningPaths == snapshot.IsCombiningPaths
                && canCancelMoveNode == snapshot.CanCancelMoveNode
                && canCommitMoveNode == snapshot.CanCommitMoveNode
                && placementMode == snapshot.PlacementMode
                && canCancelPathInteraction == snapshot.CanCancelPathInteraction
                && canCommitPlacement == snapshot.CanCommitPlacement
                && canPlaceStartAnchor == snapshot.CanPlaceStartAnchor
                && canPlaceEndAnchor == snapshot.CanPlaceEndAnchor
                && canMoveSelectedNode == snapshot.CanMoveSelectedNode
                && canRepairSelectedNode == snapshot.CanRepairSelectedNode
                && canRemoveSelectedViaPoint == snapshot.CanRemoveSelectedViaPoint
                && canSetSelectedWaitPoint == snapshot.CanSetSelectedWaitPoint
                && canClearSelectedWaitPoint == snapshot.CanClearSelectedWaitPoint
                && canSetSelectedReversalPoint == snapshot.CanSetSelectedReversalPoint
                && canClearSelectedReversalPoint == snapshot.CanClearSelectedReversalPoint
                && canCancelNewPath == snapshot.CanCancelNewPath
                && isBuildingRoute == snapshot.IsBuildingRoute
                && canContinuePath == snapshot.CanContinuePath
                && canFinishPath == snapshot.CanFinishPath
                && canBeginPassingBranch == snapshot.CanBeginPassingBranch
                && canCompletePassingBranch == snapshot.CanCompletePassingBranch
                && canRejoinPassingBranchWithVia == snapshot.CanRejoinPassingBranchWithVia
                && passingBranchInteractionRevision == snapshot.PassingBranchInteractionRevision
                && canCancelPassingBranch == snapshot.CanCancelPassingBranch
                && canRemovePassingBranch == snapshot.CanRemovePassingBranch
                && hasPendingPassingBranchCandidate == snapshot.HasPendingPassingBranchCandidate
                && passingBranchPhase == snapshot.PassingBranchPhase
                && hasPendingAmbiguousSpanCommit == snapshot.HasPendingAmbiguousSpanCommit
                && previewedRouteCandidateFromNodeIndex == snapshot.PreviewedRouteCandidateFromNodeIndex
                && previewedRouteCandidateIndex == snapshot.PreviewedRouteCandidateIndex
                && commandResultVersion == snapshot.CommandResultVersion
                && isRepairMode == snapshot.IsRepairMode
                && blockedSaveFeedbackVersion == snapshot.BlockedSaveFeedbackVersion
                && string.Equals(currentPathModel?.Name, snapshot.PathName, StringComparison.Ordinal)
                && string.Equals(currentPathModel?.Start, snapshot.PathStart, StringComparison.Ordinal)
                && string.Equals(currentPathModel?.End, snapshot.PathEnd, StringComparison.Ordinal)
                && (currentPathModel?.PlayerPath == true) == snapshot.PlayerPath
                && paths.SequenceEqual(snapshot.Paths))
            {
                return;
            }

            PathRouteResolution resolution = currentPathModel == null ? null : pathEditor.ResolveCurrent(currentPathModel);
            ImmutableArray<TrainPathDiagnosticRow> diagnostics = BuildDiagnostics(resolution, pathEditor);

            TrainPathSnapshot updatedSnapshot = new TrainPathSnapshot
            {
                PathEditorOwner = pathEditor,
                PathLifetime = pathLifetime,
                NodeMenuOwnership = nodeMenuOwnership,
                Paths = paths,
                Comparisons = cachedComparisons,
                CompositionSources = cachedCompositionSources,
                CanAppendSavedPath = canAppendSavedPath,
                IsAppendingSavedPath = isAppendingSavedPath,
                CanCombineSelectedPaths = canCombineSelectedPaths,
                IsCombiningPaths = isCombiningPaths,
                CombineRequestVersion = combineStateVersion,
                CombinationCandidates = cachedCombinationCandidates,
                PreviewedCombinationIndex = previewedCombinationIndex,
                SelectedPathId = selectedPathId,
                Nodes = isRepairMode ? BuildAuthoredNodes(currentPathModel, resolution) : BuildNodes(authoredPath),
                SelectedNodeIndex = selectedNodeIndex,
                Metadata = BuildMetadata(pathEditor, authoredPath, currentPathModel, isRepairMode),
                PathName = currentPathModel?.Name,
                PathStart = currentPathModel?.Start,
                PathEnd = currentPathModel?.End,
                PlayerPath = currentPathModel?.PlayerPath == true,
                RouteCandidates = isRepairMode && !hasPendingAmbiguousSpanCommit ? ImmutableArray<TrainPathRouteCandidateRow>.Empty : BuildRouteCandidates(pathEditor),
                HasPendingAmbiguousSpanCommit = hasPendingAmbiguousSpanCommit,
                PreviewedRouteCandidateFromNodeIndex = previewedRouteCandidateFromNodeIndex,
                PreviewedRouteCandidateIndex = previewedRouteCandidateIndex,
                Diagnostics = diagnostics,
                IsRepairMode = isRepairMode,
                BlockedSaveMessage = BuildBlockedSaveFeedback(),
                BlockedSaveDiagnostic = FindDiagnosticRow(diagnostics, blockedSaveValidation?.HighestActionableDiagnostic),
                BlockedSaveFeedbackVersion = blockedSaveFeedbackVersion,
                CanUndo = canUndo,
                CanRedo = canRedo,
                CanSavePath = canSavePath,
                CanSnapToTrack = canSnapToTrack,
                CanReversePath = canReversePath,
                CanCancelMoveNode = canCancelMoveNode,
                CanCommitMoveNode = canCommitMoveNode,
                PlacementMode = placementMode,
                CanCancelPathInteraction = canCancelPathInteraction,
                CanCommitPlacement = canCommitPlacement,
                CanPlaceStartAnchor = canPlaceStartAnchor,
                CanPlaceEndAnchor = canPlaceEndAnchor,
                CanMoveSelectedNode = canMoveSelectedNode,
                CanRepairSelectedNode = canRepairSelectedNode,
                CanRemoveSelectedViaPoint = canRemoveSelectedViaPoint,
                CanSetSelectedWaitPoint = canSetSelectedWaitPoint,
                CanClearSelectedWaitPoint = canClearSelectedWaitPoint,
                CanSetSelectedReversalPoint = canSetSelectedReversalPoint,
                CanClearSelectedReversalPoint = canClearSelectedReversalPoint,
                CanCancelNewPath = canCancelNewPath,
                IsBuildingRoute = isBuildingRoute,
                CanContinuePath = canContinuePath,
                CanFinishPath = canFinishPath,
                CanBeginPassingBranch = canBeginPassingBranch,
                CanCompletePassingBranch = canCompletePassingBranch,
                CanRejoinPassingBranchWithVia = canRejoinPassingBranchWithVia,
                PassingBranchInteractionRevision = passingBranchInteractionRevision,
                CanCancelPassingBranch = canCancelPassingBranch,
                CanRemovePassingBranch = canRemovePassingBranch,
                HasPendingPassingBranchCandidate = hasPendingPassingBranchCandidate,
                PassingBranchPhase = passingBranchPhase,
                CommandResultMessage = commandResultMessage,
                CommandResultIsWarning = commandResultIsWarning,
                CommandResultVersion = commandResultVersion,
            };

            if (!ReferenceEquals(pathEditor, pathEditorAccessor()) || pathLifetime != pathEditor.PathLifetime
                || !nodeMenuOwnership.IsCurrent(pathEditor))
                return;

            lastPathId = selectedPathId;
            lastNodeCount = nodeCount;
            lastSnapshotVersion = currentSnapshotVersion;
            snapshot = updatedSnapshot;
        }

        /// <summary>
        /// Selects (loads) the path with the given id for editing, or clears the selection when
        /// <paramref name="pathId"/> is null/empty. Returns nothing; failures are reported through the next
        /// snapshot (the path will not become selected) and surfaced by the view model as a status message.
        /// Safe to call from the WPF UI thread.
        /// </summary>
        internal void SelectPath(string pathId)
        {
            gameThreadInvoker(() =>
            {
                CaptureTransientCurrentPath();

                if (string.IsNullOrEmpty(pathId))
                {
                    unloadPathAction();
                    MarkDirty();
                    return;
                }

                PathModelHeader path = transientPaths.TryGetValue(pathId, out TransientPathDraft transientPath)
                    ? transientPath
                    : cachedPaths.FirstOrDefault(p => string.Equals(p.Id, pathId, StringComparison.OrdinalIgnoreCase));
                if (path == null)
                {
                    commandResultMessage = $"Path '{pathId}' is no longer available.";
                    commandResultIsWarning = true;
                    commandResultVersion++;
                    MarkDirty();
                    return;
                }

                loadPathAction(path);
                MarkDirty();
            });
        }

        /// <summary>Requests an independent saved overlay. The route/content witness prevents queued cross-route commands.</summary>
        internal void ComparePath(TrainPathComparisonRow row, bool selected)
        {
            ArgumentNullException.ThrowIfNull(row);
            gameThreadInvoker(() =>
            {
                if (setComparisonAsync == null || !cachedComparisons.Any(current => current.RouteContentVersion == row.RouteContentVersion
                    && string.Equals(current.Id, row.Id, StringComparison.OrdinalIgnoreCase)))
                    return;
                GameWindow.ObserveGameThreadOperation(setComparisonAsync(row.Id, selected));
            });
        }

        /// <summary>Updates route-owned comparison state without consulting dirty or transient editor paths.</summary>
        internal void UpdateComparisons(ImmutableArray<TrainPathComparisonRow> rows)
        {
            cachedComparisons = setComparisonAsync == null || rows.IsDefault ? ImmutableArray<TrainPathComparisonRow>.Empty : rows;
            MarkDirty();
        }

        /// <summary>Publishes a completed hover only while its editor still belongs to this tool window.</summary>
        internal void ReportPreviewResult(PathEditor owner, PathEditorCommandResult result)
        {
            if (!ReferenceEquals(owner, pathEditorAccessor()))
                return;

            PublishCommandResult(result);
            if (!result.Success)
                LogPreviewFailed(Logger, result.Message);
            MarkDirty();
        }

        /// <summary>Publishes actual comparison completion or refusal independently of editor mutations.</summary>
        internal void ReportComparisonStatus(string message, bool warning)
        {
            commandResultMessage = message;
            commandResultIsWarning = warning;
            commandResultVersion++;
            MarkDirty();
        }

        /// <summary>Submits source intent without selecting or loading that path as the active editor.</summary>
        internal void SetSavedPathComposition(TrainPathCompositionSourceRow source, bool append)
        {
            InvokeEditorAction(_ =>
            {
                if (setCompositionAsync == null)
                {
                    LogSavedPathCompositionUnavailable(Logger);
                    return;
                }
                if (append && (source == null || !cachedCompositionSources.Contains(source)))
                {
                    ReportCompositionResult(PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("The saved-path list changed. Select a current source to retry."), null));
                    return;
                }
                GameWindow.ObserveGameThreadOperation(setCompositionAsync(source, append));
            });
        }

        /// <summary>Publishes saved-source and request state without rebuilding it on each frame.</summary>
        internal void UpdateCompositionState(ImmutableArray<TrainPathCompositionSourceRow> sources, bool isLoading)
        {
            cachedCompositionSources = setCompositionAsync == null || sources.IsDefault ? ImmutableArray<TrainPathCompositionSourceRow>.Empty : sources;
            isAppendingSavedPath = setCompositionAsync != null && isLoading;
            MarkDirty();
        }

        internal void ReportCompositionResult(PathEditorCommandResult result)
        {
            PublishCommandResult(result);
            if (!result.Success)
                LogCompositionFailed(Logger, result.Message);
            MarkDirty();
        }

        /// <summary>Publishes combine progress; inputs are the existing saved comparison selections.</summary>
        internal void UpdateCombineState(bool isLoading)
            => UpdateCombineState(isLoading, combineStateVersion, ImmutableArray<TrainPathCombinationRow>.Empty, -1);

        internal void UpdateCombineState(bool isLoading, long requestVersion, ImmutableArray<TrainPathCombinationRow> candidates, int previewedIndex)
        {
            isCombiningPaths = combinePathsAsync != null && isLoading;
            combineStateVersion = requestVersion;
            cachedCombinationCandidates = candidates;
            previewedCombinationIndex = previewedIndex;
            MarkDirty();
        }

        /// <summary>Combines the two checked saved paths, or cancels an outstanding request.</summary>
        internal void CombineSelectedPaths(bool combine)
        {
            TrainPathSnapshot expected = snapshot;
            gameThreadInvoker(() =>
            {
                if (combinePathsAsync == null)
                {
                    ReportCombineResult(PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("Combine Paths is not available in this host."), pathEditorAccessor()?.TryCaptureCurrentPathModel()));
                    return;
                }
                if (expected.CombineRequestVersion != combineStateVersion || combine && (!expected.CanCombineSelectedPaths
                    || !expected.Comparisons.Where(row => row.IsSelected).SequenceEqual(cachedComparisons.Where(row => row.IsSelected))))
                {
                    ReportCombineResult(PathEditorCommandResult.Failed(PathEditor.CombineSourceChangedMessage,
                        PathEditorMessageKind.CombineSelectionChangedWhileLoading, pathEditorAccessor()?.TryCaptureCurrentPathModel()));
                    return;
                }
                GameWindow.ObserveGameThreadOperation(combinePathsAsync(combine));
            });
        }

        internal void ReportCombineResult(PathEditorCommandResult result)
        {
            PublishCommandResult(result);
            if (!result.Success)
                LogCombineFailed(Logger, result.Message);
            MarkDirty();
        }

        internal void SelectPathCombination(TrainPathCombinationRow row, PathCombinationAction action)
        {
            ArgumentNullException.ThrowIfNull(row);
            gameThreadInvoker(() =>
            {
                if (selectPathCombinationAsync == null || !cachedCombinationCandidates.Contains(row))
                {
                    ReportCombineResult(PathEditorCommandResult.Failed(PathEditor.CombineSourceChangedMessage,
                        PathEditorMessageKind.CombineSelectionChangedWhileLoading, pathEditorAccessor()?.TryCaptureCurrentPathModel()));
                    return;
                }
                GameWindow.ObserveGameThreadOperation(selectPathCombinationAsync(row.RequestVersion, row.CandidateIndex, action));
            });
        }

        internal void StartNewPathAt(PathNode anchor, bool isJunction)
        {
            ArgumentNullException.ThrowIfNull(anchor);

            gameThreadInvoker(() =>
            {
                CaptureTransientCurrentPath();
                createPathAction();
                PathEditor pathEditor = pathEditorAccessor();
                if (pathEditor == null)
                    return;

                PathEditorCommandResult result = pathEditor.SetStartAnchorCommand(anchor, isJunction);
                if (!result.Success)
                    LogStartAnchorPlacementFailed(Logger, result.Message);
                MarkDirty();
            });
        }

        internal void HighlightDiagnosticTarget(int nodeIndex, int fromNodeIndex, int toNodeIndex)
            => InvokeEditorAction(pathEditor => pathEditor.HighlightDiagnosticTarget(nodeIndex, fromNodeIndex, toNodeIndex));

        internal void RepairDiagnosticNode(int nodeIndex)
            => ExecuteEditorCommand(pathEditor => pathEditor.RepairSelectedNodeCommand(nodeIndex));

        /// <summary>
        /// Highlights the path node with the given index on the map (or clears the highlight when negative).
        /// Safe to call from the WPF UI thread.
        /// </summary>
        internal void HighlightNode(int index)
        {
            InvokeEditorAction(pathEditor =>
            {
                pathEditor.SelectAuthoredNode(index);
            });
        }

        internal void Undo() => InvokeEditorMutation(pathEditor => pathEditor.Undo());

        internal void Redo() => InvokeEditorMutation(pathEditor => pathEditor.Redo());

        internal void CancelPathInteraction()
        {
            ImmutableArray<TrainPathCombinationRow> choices = CurrentDisplayedCommandSnapshot?.CombinationCandidates ?? cachedCombinationCandidates;
            if (!choices.IsEmpty)
                SelectPathCombination(choices[0], PathCombinationAction.Cancel);
            else
                ExecuteEditorCommand(pathEditor => pathEditor.CancelPathInteractionCommand());
        }

        internal void RemoveSelectedViaPoint()
            => ExecuteEditorCommand(pathEditor => pathEditor.RemoveViaPointCommand(pathEditor.SelectedAuthoredNodeIndex));

        internal void CycleRouteCandidate(int direction)
        {
            TrainPathSnapshot displayed = CurrentDisplayedCommandSnapshot;
            ImmutableArray<TrainPathCombinationRow> choices = displayed?.CombinationCandidates ?? cachedCombinationCandidates;
            if (!choices.IsEmpty && direction != 0)
            {
                int current = displayed?.PreviewedCombinationIndex ?? previewedCombinationIndex;
                int next = current < 0 ? direction > 0 ? 0 : choices.Length - 1
                    : (current + (direction > 0 ? 1 : choices.Length - 1)) % choices.Length;
                SelectPathCombination(choices[next], PathCombinationAction.Preview);
            }
            else
                ExecuteEditorCommand(pathEditor => pathEditor.CycleRouteCandidateCommand(direction), null, allowSameDraftPreview: true);
        }

        internal void AcceptPreviewedRouteCandidate()
        {
            TrainPathSnapshot displayed = CurrentDisplayedCommandSnapshot;
            ImmutableArray<TrainPathCombinationRow> choices = displayed?.CombinationCandidates ?? cachedCombinationCandidates;
            int current = displayed?.PreviewedCombinationIndex ?? previewedCombinationIndex;
            if (!choices.IsEmpty)
                SelectPathCombination(choices[current < 0 ? 0 : current], PathCombinationAction.Accept);
            else
                ExecuteEditorCommand(pathEditor => pathEditor.AcceptPreviewedRouteCandidateCommand());
        }

        internal void SnapToTrack() => ExecuteEditorCommand(pathEditor => pathEditor.ReResolvePathCommand());

        internal void ContinuePath() => ExecuteEditorCommand(pathEditor => pathEditor.ContinuePathCommand(), activateMapInputAction);

        internal void AddRoutePointHere(PathNode anchor, bool isJunction, bool finishPath)
            => ExecuteEditorCommand(pathEditor => pathEditor.AddRoutePointHereCommand(anchor, isJunction, finishPath));

        internal void FinishPath() => ExecuteEditorCommand(pathEditor => pathEditor.FinishPathCommand());

        internal void BeginMoveNode(int nodeIndex)
        {
            ExecuteEditorCommand(pathEditor => pathEditor.BeginMoveNodeCommand(nodeIndex), activateMapInputAction);
        }

        internal void CommitMoveNode() => ExecuteEditorCommand(pathEditor => pathEditor.CommitMoveNodeCommand());

        internal void CancelMoveNode() => ExecuteEditorCommand(pathEditor => pathEditor.CancelMoveNodeCommand());

        internal void BeginStartAnchorPlacement()
            => ExecuteEditorCommand(pathEditor => pathEditor.BeginStartAnchorPlacementCommand(), activateMapInputAction);

        internal void BeginEndAnchorPlacement()
            => ExecuteEditorCommand(pathEditor => pathEditor.BeginEndAnchorPlacementCommand(), activateMapInputAction);

        internal void SetStartAnchor(PathNode anchor, bool isJunction)
            => ExecuteEditorCommand(pathEditor => pathEditor.SetStartAnchorCommand(anchor, isJunction));

        internal void SetEndAnchor(PathNode anchor, bool isJunction)
            => ExecuteEditorCommand(pathEditor => pathEditor.SetEndAnchorCommand(anchor, isJunction));

        internal void CancelPlacement() => ExecuteEditorCommand(pathEditor => pathEditor.CancelPlacementCommand());

        internal void CommitPlacement() => ExecuteEditorCommand(pathEditor => pathEditor.CommitPlacementCommand());

        internal void RepairSelectedNode(int nodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.RepairSelectedNodeCommand(nodeIndex));

        internal void SetWaitPoint(int nodeIndex, int waitTimeSeconds) => ExecuteEditorCommand(pathEditor => pathEditor.SetWaitPointCommand(nodeIndex, waitTimeSeconds));

        internal void SetWaitOperation(int nodeIndex, PathNodeWaitInfo operation)
            => ExecuteEditorCommand(pathEditor => pathEditor.SetWaitOperationCommand(nodeIndex, operation));

        internal void ClearWaitPoint(int nodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.ClearWaitPointCommand(nodeIndex));

        internal void RemoveRestOfPath(int nodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.RemoveRestOfPathCommand(nodeIndex));

        internal void SetReversalPoint(int nodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.SetReversalPointCommand(nodeIndex));

        internal void ClearReversalPoint(int nodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.ClearReversalPointCommand(nodeIndex));

        /// <summary>Executes the bounded whole-path reverse command on the game thread and publishes its actual result.</summary>
        internal void ReversePath() => ExecuteEditorCommand(pathEditor => pathEditor.ReversePathCommand());

        internal void BeginViaPointPlacement(int afterNodeIndex)
            => ExecuteEditorCommand(pathEditor => pathEditor.BeginViaPointPlacementCommand(afterNodeIndex), activateMapInputAction);

        internal void BeginViaPointPlacementAt(int afterNodeIndex, PathNode anchor)
            => ExecuteEditorCommand(pathEditor => pathEditor.BeginViaPointPlacementAtCommand(afterNodeIndex, anchor), activateMapInputAction);

        internal void AddViaPointHere(int afterNodeIndex, PathNode anchor, bool isJunction)
            => ExecuteEditorCommand(pathEditor => pathEditor.AddViaPointHereCommand(afterNodeIndex, anchor, isJunction));

        internal void RemoveViaPoint(int nodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.RemoveViaPointCommand(nodeIndex));

        internal void BeginPassingBranch(int startNodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.BeginPassingBranchCommand(startNodeIndex));

        internal void CompletePassingBranch(int rejoinNodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.CompletePassingBranchCommand(rejoinNodeIndex));

        /// <summary>Begins guided via placement after selecting only a structural rejoin.</summary>
        internal void RejoinPassingBranchWithVia(int rejoinNodeIndex)
            => ExecuteEditorCommand(pathEditor => pathEditor.RejoinPassingBranchWithViaCommand(rejoinNodeIndex), activateMapInputAction);

        /// <summary>Previews the snapped map-menu via without confirming or publishing it.</summary>
        internal void PreviewPassingBranchVia(PathNode anchor, bool isJunction)
            => ExecuteEditorCommand(pathEditor => pathEditor.PreviewPassingBranchViaCommand(anchor, isJunction));

        internal void CancelPassingBranch() => ExecuteEditorCommand(pathEditor => pathEditor.CancelPassingBranchCommand());

        internal void RemovePassingBranch(int startNodeIndex) => ExecuteEditorCommand(pathEditor => pathEditor.RemovePassingBranchCommand(startNodeIndex));

        internal void PreviewRouteCandidate(int fromNodeIndex, int candidateIndex)
            => ExecuteEditorCommand(pathEditor => pathEditor.PreviewRouteCandidateCommand(fromNodeIndex, candidateIndex), null, allowSameDraftPreview: true);

        internal void ClearRouteCandidatePreview() => InvokeEditorAction(pathEditor => pathEditor.ClearRouteCandidatePreview());

        internal void AcceptRouteCandidate(int fromNodeIndex, int candidateIndex) => ExecuteEditorCommand(pathEditor => pathEditor.AcceptRouteCandidateCommand(fromNodeIndex, candidateIndex));

        internal bool CanCreatePath => toolingContextAccessor() != null;

        internal bool CanValidatePaths => toolingContextAccessor() != null;

        internal bool CanSavePath
        {
            get
            {
                PathEditor pathEditor = pathEditorAccessor();
                return pathEditor?.TrainPath != null && pathEditor.HasUnsavedChanges && !pathEditor.IsSaveInProgress
                    && !pathEditor.CanCancelPathInteraction;
            }
        }

        internal bool CanCancelNewPath => pathEditorAccessor()?.IsNewPath == true;

        internal void CreatePath()
        {
            gameThreadInvoker(() =>
            {
                CaptureTransientCurrentPath();
                createPathAction();
                MarkDirty();
            });
        }

        /// <summary>
        /// Cancels the active unsaved New Path model. Persisted paths and their transient edits are unaffected.
        /// </summary>
        internal void CancelNewPath()
        {
            InvokeEditorAction(pathEditor =>
            {
                if (pathEditor?.IsNewPath != true)
                {
                    PublishCommandResult(PathEditorCommandResult.Failed("No unsaved new path is active.", pathEditor?.TryCaptureCurrentPathModel()));
                    MarkDirty();
                    return;
                }

                PathModel canceledPath = pathEditor.TryCaptureCurrentPathModel();
                transientPaths.Remove(PathEditor.NewPathId);
                unloadPathAction();
                PublishCommandResult(PathEditorCommandResult.Succeeded("New path canceled.", canceledPath));
                MarkDirty();
            });
        }

        internal void StartNewPathPlacement()
        {
            gameThreadInvoker(() =>
            {
                CaptureTransientCurrentPath();
                createPathAction();
                PathEditor pathEditor = pathEditorAccessor();
                if (pathEditor == null)
                {
                    PathEditorCommandResult unavailable = PathEditorCommandResult.Failed("Cannot start a new path because no path editor is active.", null);
                    PublishCommandResult(unavailable);
                    LogNewPathEditorUnavailable(Logger, unavailable.Message);
                    MarkDirty();
                    return;
                }

                PathEditorCommandResult result = pathEditor.BeginStartAnchorPlacementCommand();
                PublishCommandResult(result);
                if (result.Success)
                    activateMapInputAction();
                else
                    LogBeginStartAnchorPlacementFailed(Logger, result.Message);
                MarkDirty();
            });
        }

        internal void SavePath()
        {
            InvokeEditorAction(pathEditor =>
            {
                PathModel currentModel = pathEditor.TryCaptureCurrentPathModel();
                if (currentModel == null || string.IsNullOrWhiteSpace(currentModel.Name)
                    || currentModel.Name.Trim().IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0
                    || currentModel.Name.Trim() is "." or "..")
                {
                    commandResultMessage = "Enter a path name without filename-invalid characters before saving.";
                    commandResultIsWarning = true;
                    commandResultVersion++;
                    MarkDirty();
                    return;
                }

                PathPersistenceValidationResult validation = pathEditor.ValidateCurrentPathForPersistence();
                if (!validation.PersistenceAllowed)
                {
                    ReportBlockedSave(validation, pathEditor.TryCaptureCurrentPathModel());
                    return;
                }

                ClearBlockedSaveFeedback();
                savePathAction();
                MarkDirty();
            });
        }

        internal void SetMetadata(string name, string start, string end, bool playerPath)
            => ExecuteEditorCommand(pathEditor => pathEditor.SetMetadataCommand(name, start, end, playerPath));

        /// <summary>Collects node entries on the owner without blocking WPF. A rejected session admission need not complete.</summary>
        internal void RequestNodeMenu(PathEditorMenuRequest ownership, int nodeIndex, Action<PathEditorMenuRequest> completed)
        {
            ArgumentNullException.ThrowIfNull(ownership);
            ArgumentNullException.ThrowIfNull(completed);
            gameThreadInvoker(() => completed(CaptureNodeMenuRequest(ownership, nodeIndex)));
        }

        private PathEditorMenuRequest CaptureNodeMenuRequest(PathEditorMenuRequest ownership, int nodeIndex)
        {
            PathEditor pathEditor = pathEditorAccessor();
            if (!ownership.IsCurrent(pathEditor))
                return PathEditorMenuRequest.Empty;

            PathModel model = pathEditor.TryCaptureCurrentPathModel();
            if (model == null || nodeIndex < 0 || nodeIndex >= model.PathNodes.Length)
                return PathEditorMenuRequest.Empty;

            return ownership.WithItems(MapContextMenuActionBuilder.BuildNodeActions(nodeIndex, BuildMapContextMenuState(pathEditor, nodeIndex)),
                pathEditorAccessor());
        }

        private static MapContextMenuActionBuilder.MapContextMenuState BuildMapContextMenuState(PathEditor pathEditor, int nodeIndex)
        {
            MapContextMenuActionBuilder.MapContextMenuState state = new MapContextMenuActionBuilder.MapContextMenuState()
            {
                CanBeginPassingBranch = pathEditor.CanBeginPassingBranch(nodeIndex),
                CanCompletePassingBranch = pathEditor.CanCompletePassingBranch(nodeIndex),
                CanRejoinPassingBranchWithVia = pathEditor.CanRejoinPassingBranchWithVia(nodeIndex),
                CanCancelPassingBranch = pathEditor.CanCancelPassingBranch,
                CanRemovePassingBranch = pathEditor.CanRemovePassingBranch(nodeIndex),
                IsPlacementActive = pathEditor.IsPlacementActive,
                IsPlacingPassingBranchVia = pathEditor.IsPlacingPassingBranchVia,
                CanConfirmPassingBranchVia = pathEditor.IsPlacingPassingBranchVia && pathEditor.CanCommitPlacement,
                CanMoveNode = pathEditor.CanMoveNode(nodeIndex),
                CanClearWaitPoint = pathEditor.CanClearWaitPoint(nodeIndex),
                CanSetReversalPoint = pathEditor.CanSetReversalPoint(nodeIndex),
                CanClearReversalPoint = pathEditor.CanClearReversalPoint(nodeIndex),
                CanRemoveViaPoint = pathEditor.CanRemoveViaPoint(nodeIndex),
                CanRepairNode = pathEditor.CanRepairNode(nodeIndex),
                CanRemoveRestOfPath = pathEditor.CanRemoveRestOfPath(nodeIndex),
            };
            return state;
        }

        internal void ExecuteNodeAction(MapContextMenuAction action, int nodeIndex)
        {
            Func<PathEditor, PathEditorCommandResult> command = CreateNodeActionCommand(action, nodeIndex);
            if (command == null)
            {
                LogUnsupportedPathNodeAction(Logger, action);
                return;
            }

            ExecuteEditorCommand(command, action is MapContextMenuAction.MoveNode or MapContextMenuAction.RejoinPassingBranchWithVia
                ? activateMapInputAction : null);
        }

        /// <summary>Dispatches a captured menu entry with its ownership checked in the final game-thread callback.</summary>
        internal void ExecuteNodeAction(PathEditorMenuRequest request, MapContextMenuItem item)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(item);
            gameThreadInvoker(() =>
            {
                PathEditor pathEditor = pathEditorAccessor();
                if (!request.Items.Contains(item) || !request.IsCurrent(pathEditor))
                {
                    PublishCommandResult(PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString(
                        "The passing-branch interaction changed before the queued command ran; retry the current action."), pathEditor?.TryCaptureCurrentPathModel()));
                    MarkDirty();
                    return;
                }

                Func<PathEditor, PathEditorCommandResult> command = CreateNodeActionCommand(item.Action, item.NodeIndex);
                if (command == null)
                {
                    LogUnsupportedPathNodeAction(Logger, item.Action);
                    return;
                }

                ApplyEditorCommand(pathEditor, command, item.Action is MapContextMenuAction.MoveNode or MapContextMenuAction.RejoinPassingBranchWithVia
                    ? activateMapInputAction : null);
            });
        }

        private static Func<PathEditor, PathEditorCommandResult> CreateNodeActionCommand(MapContextMenuAction action, int nodeIndex)
            => action switch
            {
                MapContextMenuAction.MoveNode => editor => editor.BeginMoveNodeCommand(nodeIndex),
                MapContextMenuAction.CancelPlacement => editor => editor.CancelPlacementCommand(),
                MapContextMenuAction.ClearWaitPoint => editor => editor.ClearWaitPointCommand(nodeIndex),
                MapContextMenuAction.SetReversalPoint => editor => editor.SetReversalPointCommand(nodeIndex),
                MapContextMenuAction.ClearReversalPoint => editor => editor.ClearReversalPointCommand(nodeIndex),
                MapContextMenuAction.RemoveViaPoint => editor => editor.RemoveViaPointCommand(nodeIndex),
                MapContextMenuAction.RepairNode => editor => editor.RepairSelectedNodeCommand(nodeIndex),
                MapContextMenuAction.StartPassingBranch => editor => editor.BeginPassingBranchCommand(nodeIndex),
                MapContextMenuAction.RejoinPassingBranch => editor => editor.CompletePassingBranchCommand(nodeIndex),
                MapContextMenuAction.RejoinPassingBranchWithVia => editor => editor.RejoinPassingBranchWithViaCommand(nodeIndex),
                MapContextMenuAction.ConfirmPassingBranchVia => editor => editor.CommitPlacementCommand(),
                MapContextMenuAction.CancelPassingBranch => editor => editor.CancelPassingBranchCommand(),
                MapContextMenuAction.RemovePassingBranch => editor => editor.RemovePassingBranchCommand(nodeIndex),
                MapContextMenuAction.RemoveRestOfPath => editor => editor.RemoveRestOfPathCommand(nodeIndex),
                _ => null,
            };

        internal bool ReportBlockedSave(PathPersistenceValidationResult validation, PathModel sourceModel)
        {
            ArgumentNullException.ThrowIfNull(validation);
            ArgumentNullException.ThrowIfNull(sourceModel);

            if (!ReferenceEquals(pathEditorAccessor()?.TryCaptureCurrentPathModel(), sourceModel))
                return false;

            blockedSaveValidation = validation;
            blockedSaveSourceModel = sourceModel;
            blockedSaveFeedbackVersion++;
            MarkDirty();
            return true;
        }

        internal bool ReportSaveFailure(string message, PathModel sourceModel)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(message);
            ArgumentNullException.ThrowIfNull(sourceModel);

            if (!ReferenceEquals(pathEditorAccessor()?.TryCaptureCurrentPathModel(), sourceModel))
                return false;

            PublishCommandResult(PathEditorCommandResult.Failed(message, sourceModel));
            MarkDirty();
            return true;
        }

        private void ClearBlockedSaveFeedback()
        {
            if (blockedSaveValidation == null)
                return;

            blockedSaveValidation = null;
            blockedSaveSourceModel = null;
            blockedSaveFeedbackVersion++;
        }

        private void ExecuteEditorCommand(Func<PathEditor, PathEditorCommandResult> command)
            => ExecuteEditorCommand(command, null);

        private void ExecuteEditorCommand(Func<PathEditor, PathEditorCommandResult> command, Action onSuccess)
            => ExecuteEditorCommand(command, onSuccess, allowSameDraftPreview: false);

        private void ExecuteEditorCommand(Func<PathEditor, PathEditorCommandResult> command, Action onSuccess, bool allowSameDraftPreview)
        {
            ArgumentNullException.ThrowIfNull(command);

            TrainPathSnapshot displayed = CurrentDisplayedCommandSnapshot;
            PathEditor owner = displayed == null ? pathEditorAccessor() : null;
            PathEditorMenuRequest ownership = displayed?.NodeMenuOwnership ?? PathEditorMenuRequest.Capture(owner);
            bool wasPassingInteraction = displayed?.CanCancelPassingBranch ?? owner?.CanCancelPassingBranch == true;
            bool wasCombinationInteraction = displayed == null ? owner?.IsChoosingPathCombination == true : !displayed.CombinationCandidates.IsEmpty;

            InvokeEditorAction(pathEditor =>
            {
                if (wasCombinationInteraction || pathEditor.IsChoosingPathCombination)
                {
                    ReportCombineResult(PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString(
                        "Finish or cancel the path combination before editing the path."), pathEditor.TryCaptureCurrentPathModel()));
                    return;
                }
                if ((wasPassingInteraction || pathEditor.CanCancelPassingBranch)
                    && !ownership.IsCurrent(pathEditor, allowSameDraftPreview))
                {
                    PublishCommandResult(PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString(
                        "The passing-branch interaction changed before the queued command ran; retry the current action."), pathEditor.TryCaptureCurrentPathModel()));
                    MarkDirty();
                    return;
                }

                ApplyEditorCommand(pathEditor, command, onSuccess);
            });
        }

        private void ApplyEditorCommand(PathEditor pathEditor, Func<PathEditor, PathEditorCommandResult> command, Action onSuccess)
        {
            PathEditorCommandResult result = command(pathEditor);
            PublishCommandResult(result);
            MarkDirty();
            if (result.Success)
            {
                onSuccess?.Invoke();
                return;
            }

            LogEditorCommandFailed(Logger, result.Message);
        }

        private void PublishCommandResult(PathEditorCommandResult result)
        {
            ArgumentNullException.ThrowIfNull(result);

            // Keyed on the structured PathEditorMessageKind tagged at each message's origin, not on the English
            // Message text, so this mapping cannot drift from its match the way a string-literal switch could.
            commandResultMessage = result.MessageKind switch
            {
                PathEditorMessageKind.BasicWaitTimeOutOfRange =>
                    CatalogManager.Catalog.GetString("Basic wait time must be between 1 and 29999 seconds. Values of 30000 or greater may encode legacy AI operations instead of a duration."),
                PathEditorMessageKind.InvalidWaitOperation =>
                    CatalogManager.Catalog.GetString("The selected advanced wait operation has invalid parameters."),
                PathEditorMessageKind.WaitOperationSet =>
                    CatalogManager.Catalog.GetString("Advanced wait operation set."),
                PathEditorMessageKind.WaitOperationUnchanged =>
                    CatalogManager.Catalog.GetString("Wait operation is already set."),
                PathEditorMessageKind.ReverseChainRequired =>
                    CatalogManager.Catalog.GetString("Reverse Path requires a complete, reachable main chain with exactly one Start and End and at least two nodes."),
                PathEditorMessageKind.ReverseUnsupportedData =>
                    CatalogManager.Catalog.GetString("Reverse Path supports only main paths with basic interior waits of 1 to 29999 seconds and no endpoint or junction waits, reversals, siding links, invalid nodes, or unknown flags."),
                PathEditorMessageKind.PathReversed => CatalogManager.Catalog.GetString("Path reversed."),
                PathEditorMessageKind.ReverseUnavailable =>
                    CatalogManager.Catalog.GetString("Reverse Path is unavailable during repair, placement, route selection, or saving."),
                PathEditorMessageKind.ReverseRouteRequired =>
                    CatalogManager.Catalog.GetString("Reverse Path requires an unambiguous route with exactly reversed track edges and matching anchors."),
                PathEditorMessageKind.ReverseSaveRequired =>
                    CatalogManager.Catalog.GetString("Reverse Path requires both directions to pass normal save validation."),
                PathEditorMessageKind.CompositionComposedAtMatchingEndpoint => CatalogManager.Catalog.GetString("Path extension composed at the matching endpoint."),
                PathEditorMessageKind.CompositionSourceChangedWhileLoading =>
                    CatalogManager.Catalog.GetString("The current path changed while its extension was loading. Select the saved path again to retry."),
                PathEditorMessageKind.CompositionChooseDifferentExtension => CatalogManager.Catalog.GetString("Choose a different saved path as the extension."),
                PathEditorMessageKind.CompositionRouteMismatch => CatalogManager.Catalog.GetString("Both paths must belong to the same route."),
                PathEditorMessageKind.CompositionChainRequired =>
                    CatalogManager.Catalog.GetString("Path composition requires complete, reachable, event-free main paths with exactly one Start and End and no siding links or wait payloads."),
                PathEditorMessageKind.CompositionRouteRequired =>
                    CatalogManager.Catalog.GetString("Path composition requires unambiguous matching track anchors and continuous routes without repeated track nodes or duplicate connectors."),
                PathEditorMessageKind.CompositionEndpointRequired =>
                    CatalogManager.Catalog.GetString("The current end and extension start must have the same track node, section, and stored location. Move the endpoints into alignment before composing paths."),
                PathEditorMessageKind.CompositionContinuityRequired =>
                    CatalogManager.Catalog.GetString("Path composition would change a selected track route or require a reversal at the join. Choose an extension with a compatible departure direction."),
                PathEditorMessageKind.CombineChooseDifferentPaths => CatalogManager.Catalog.GetString("Choose two different saved paths to combine."),
                PathEditorMessageKind.CombineRouteMismatch => CatalogManager.Catalog.GetString("Both paths must belong to the same route."),
                PathEditorMessageKind.CombineChainRequired =>
                    CatalogManager.Catalog.GetString("Path combination requires complete, reachable main paths with exactly one Start and End, no siding links, and only basic interior waits of 1 to 29999 seconds."),
                PathEditorMessageKind.CombineUnconnectable =>
                    CatalogManager.Catalog.GetString("No supported orientation connects these two paths. Add via points to bridge them manually, or choose different paths."),
                PathEditorMessageKind.CombineOrientationAmbiguous =>
                    CatalogManager.Catalog.GetString("More than one orientation connects these two paths. Preview and accept an orientation using Combine Paths."),
                PathEditorMessageKind.CombineCombined => CatalogManager.Catalog.GetString("Paths combined into a new unsaved path."),
                PathEditorMessageKind.CombineUnavailable =>
                    CatalogManager.Catalog.GetString("Combine Paths is unavailable during repair, placement, route selection, or saving."),
                PathEditorMessageKind.CombineSelectionChangedWhileLoading =>
                    CatalogManager.Catalog.GetString("The selected paths or editor changed while loading. Select two saved paths again to retry."),
                PathEditorMessageKind.PassingBranchOutcome when result.MessageFormat != null =>
                    LocalizePassingBranchMessage(result.MessageFormat),
                _ => result.Message switch
                {
                    "Adding a passing branch must preserve the main route and every existing passing branch." =>
                        CatalogManager.Catalog.GetString("Adding a passing branch must preserve the main route and every existing passing branch."),
                    "Passing-branch materialization did not preserve the selected route or supported events." =>
                        CatalogManager.Catalog.GetString("Passing-branch materialization did not preserve the selected route or supported events."),
                    "Passing-branch preview resolved." => CatalogManager.Catalog.GetString("Passing-branch preview resolved."),
                    "The forced passing via cannot form a continuous, physically distinct branch with the unchanged main route." =>
                        CatalogManager.Catalog.GetString("The forced passing via cannot form a continuous, physically distinct branch with the unchanged main route."),
                    "Passing-branch via previewed; confirm this via or choose another track location." =>
                        CatalogManager.Catalog.GetString("Passing-branch via previewed; confirm this via or choose another track location."),
                    _ => result.Message,
                },
            };
            commandResultIsWarning = !result.Success;
            commandResultVersion++;
        }

        private static string LocalizePassingBranchMessage(FormattableString message)
        {
            // Match stable source templates, never formatted text or indexes reconstructed from the edited model.
            return message.Format switch
            {
                "At most two strictly separated passing branches can be authored." =>
                    CatalogManager.Catalog.GetString("At most two strictly separated passing branches can be authored."),
                "Passing branches must be strictly separated; touching, nested, or overlapping branches are not supported." =>
                    CatalogManager.Catalog.GetString("Passing branches must be strictly separated; touching, nested, or overlapping branches are not supported."),
                "The passing branch is cyclic, shared, nested, or does not rejoin the main route." =>
                    CatalogManager.Catalog.GetString("The passing branch is cyclic, shared, nested, or does not rejoin the main route."),
                "The passing branch does not rejoin a later main-route node." =>
                    CatalogManager.Catalog.GetString("The passing branch does not rejoin a later main-route node."),
                "The path contains disconnected nodes outside the main route and passing branches." =>
                    CatalogManager.Catalog.GetString("The path contains disconnected nodes outside the main route and passing branches."),
                "Passing topology requires exactly one main-route start node." =>
                    CatalogManager.Catalog.GetString("Passing topology requires exactly one main-route start node."),
                "The passing branch already has authored interior anchors; insert a via point instead of replacing them." =>
                    CatalogManager.Catalog.GetString("The passing branch already has authored interior anchors; insert a via point instead of replacing them."),
                "The passing route candidate contains a null anchor." =>
                    CatalogManager.Catalog.GetString("The passing route candidate contains a null anchor."),
                "Node {0} is null." =>
                    CatalogManager.Catalog.GetString("Node {0} is null.", message.GetArguments()),
                "Node {0} is a start or end node and is not a via point." =>
                    CatalogManager.Catalog.GetString("Node {0} is a start or end node and is not a via point.", message.GetArguments()),
                "Node {0} does not start a passing branch." =>
                    CatalogManager.Catalog.GetString("Node {0} does not start a passing branch.", message.GetArguments()),
                "Inserted passing-branch via point at node {0}." =>
                    CatalogManager.Catalog.GetString("Inserted passing-branch via point at node {0}.", message.GetArguments()),
                "Removed passing branch from node {0}." =>
                    CatalogManager.Catalog.GetString("Removed passing branch from node {0}.", message.GetArguments()),
                "Truncating after node {0} would invalidate the passing topology: {1}" when message.GetArgument(1) is FormattableString truncationFailure =>
                    CatalogManager.Catalog.GetString("Truncating after node {0} would invalidate the passing topology: {1}",
                        message.GetArgument(0), LocalizePassingBranchMessage(truncationFailure)),
                "Removing node {0} would invalidate the supported passing branch: {1}" when message.GetArgument(1) is FormattableString removalFailure =>
                    CatalogManager.Catalog.GetString("Removing node {0} would invalidate the supported passing branch: {1}",
                        message.GetArgument(0), LocalizePassingBranchMessage(removalFailure)), _ => message.ToString(CultureInfo.InvariantCulture),
            };
        }

        // Runs against the captured path owner, marking the snapshot dirty when the mutation reports a change.
        private void InvokeEditorMutation(Func<PathEditor, bool> mutate)
        {
            InvokeEditorAction(pathEditor =>
            {
                if (mutate(pathEditor))
                    MarkDirty();
            });
        }

        /// <summary>Dispatches a rendered presentation once; named editor commands run synchronously inside its owner callback.</summary>
        internal void ExecuteDisplayedPathCommand(TrainPathSnapshot presentationSnapshot, Action<TrainPathToolWindow> command) => ExecuteDisplayedPathCommand(presentationSnapshot, command, null);

        /// <summary>Completes an admitted command with its published immutable snapshot, or null when its displayed owner was refused.</summary>
        internal void ExecuteDisplayedPathCommand(TrainPathSnapshot presentationSnapshot, Action<TrainPathToolWindow> command,
            Action<TrainPathSnapshot> completed)
        {
            ArgumentNullException.ThrowIfNull(presentationSnapshot);
            ArgumentNullException.ThrowIfNull(command);
            gameThreadInvoker(() =>
            {
                bool applied = false;
                try
                {
                    ApplyOwnedEditorAction(presentationSnapshot.PathEditorOwner, presentationSnapshot.PathLifetime, _ =>
                    {
                        TrainPathSnapshot previous = displayedCommandSnapshot;
                        int previousThreadId = displayedCommandThreadId;
                        displayedCommandSnapshot = presentationSnapshot;
                        displayedCommandThreadId = Environment.CurrentManagedThreadId;
                        try
                        {
                            command(this);
                            applied = true;
                        }
                        finally
                        {
                            displayedCommandThreadId = previousThreadId;
                            displayedCommandSnapshot = previous;
                        }
                    });
                }
                finally
                {
                    if (completed != null)
                    {
                        RefreshSnapshot();
                        TrainPathSnapshot acknowledged = snapshot;
                        completed(applied && Active && ReferenceEquals(acknowledged.PathEditorOwner, presentationSnapshot.PathEditorOwner)
                            && acknowledged.PathLifetime == presentationSnapshot.PathLifetime ? acknowledged : null);
                    }
                }
            });
        }

        // Only the synchronous owner callback may inherit displayed intent. A simultaneous native/WPF
        // submission on another thread must not inherit it, and the scope must never survive an async return.
        private TrainPathSnapshot CurrentDisplayedCommandSnapshot => displayedCommandThreadId == Environment.CurrentManagedThreadId ? displayedCommandSnapshot : null;

        private void InvokeEditorAction(Action<PathEditor> action)
        {
            TrainPathSnapshot displayed = CurrentDisplayedCommandSnapshot;
            if (displayed != null)
            {
                ApplyOwnedEditorAction(displayed.PathEditorOwner, displayed.PathLifetime, action);
                return;
            }

            PathEditor owner = pathEditorAccessor();
            long pathLifetime = owner?.PathLifetime ?? -1;
            gameThreadInvoker(() => ApplyOwnedEditorAction(owner, pathLifetime, action));
        }

        private void ApplyOwnedEditorAction(PathEditor owner, long pathLifetime, Action<PathEditor> action)
        {
            PathEditor pathEditor = pathEditorAccessor();
            if (pathEditor == null)
                return;

            if (pathEditor.IsStopped || !ReferenceEquals(owner, pathEditor) || pathLifetime != pathEditor.PathLifetime)
            {
                PublishCommandResult(PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString(
                    "The path changed before the queued command ran; retry the current action."), pathEditor.TryCaptureCurrentPathModel()));
                MarkDirty();
                return;
            }

            action(pathEditor);
        }

        /// <summary>
        /// Forces revalidation of every path for the loaded route against the current track, persisting the
        /// updated validity flags, then refreshes the cached path list so the review markers update. Awaitable so
        /// the caller can surface failures; the cache update is marshalled back onto the game thread.
        /// </summary>
        internal Task<bool> ValidateAllPaths() => validateAllPaths(UpdatePaths);

        private async Task<bool> ValidateAllPathsCore(Action<ImmutableArray<PathModelHeader>> refresh)
        {
            ITrainPathToolingContext toolingContext = toolingContextAccessor();
            if (toolingContext == null)
                return false;

            ImmutableArray<PathModelHeader> paths = await toolingContext.ValidateAllPaths().ConfigureAwait(false);
            TaskCompletionSource completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            gameThreadInvoker(() =>
            {
                if (ReferenceEquals(toolingContextAccessor(), toolingContext))
                    refresh(paths);
                completion.SetResult();
            });
            await completion.Task.ConfigureAwait(false);
            return true;
        }

        private ImmutableArray<TrainPathListRow> BuildPaths(PathModel currentPathModel)
        {
            return BuildPathRows(cachedPaths, transientPaths.Values.Select(draft => draft.Model).ToImmutableArray(), currentPathModel,
                pathEditorAccessor()?.HasUnsavedChanges == true);
        }

        internal static ImmutableArray<TrainPathListRow> BuildPathRows(ImmutableArray<PathModelHeader> savedPaths, PathModel currentPathModel)
        {
            return BuildPathRows(savedPaths, ImmutableArray<PathModel>.Empty, currentPathModel, false);
        }

        internal static ImmutableArray<TrainPathListRow> BuildPathRows(ImmutableArray<PathModelHeader> savedPaths, ImmutableArray<PathModel> transientPaths, PathModel currentPathModel)
        {
            return BuildPathRows(savedPaths, transientPaths, currentPathModel, false);
        }

        /// <summary>
        /// Builds the available-paths rows. A row is flagged as having unsaved changes when it is a transient
        /// (not yet persisted) path, or when it is the path currently open in the editor and the editor reports
        /// pending edits.
        /// </summary>
        internal static ImmutableArray<TrainPathListRow> BuildPathRows(ImmutableArray<PathModelHeader> savedPaths, ImmutableArray<PathModel> transientPaths,
            PathModel currentPathModel, bool currentPathHasUnsavedChanges)
        {
            savedPaths = savedPaths.IsDefault ? ImmutableArray<PathModelHeader>.Empty : savedPaths;
            transientPaths = transientPaths.IsDefault ? ImmutableArray<PathModel>.Empty : transientPaths;
            ImmutableArray<TrainPathListRow>.Builder builder = ImmutableArray.CreateBuilder<TrainPathListRow>();

            bool IsCurrentPath(string pathId)
                => currentPathModel != null && string.Equals(currentPathModel.Id, pathId, StringComparison.OrdinalIgnoreCase);

            if (currentPathModel != null && !savedPaths.Any(path => string.Equals(path.Id, currentPathModel.Id, StringComparison.OrdinalIgnoreCase)))
            {
                // Never persisted, so it always carries unsaved changes.
                builder.Add(new TrainPathListRow(currentPathModel.Id, currentPathModel.Name, currentPathModel.ValidationState, true));
            }

            foreach (PathModel transientPath in transientPaths.OrderBy(path => path.Name))
            {
                if (IsCurrentPath(transientPath.Id))
                    continue;
                if (savedPaths.Any(path => string.Equals(path.Id, transientPath.Id, StringComparison.OrdinalIgnoreCase)))
                    continue;

                builder.Add(new TrainPathListRow(transientPath.Id, transientPath.Name, transientPath.ValidationState, true));
            }

            foreach (PathModelHeader path in savedPaths.OrderBy(p => p.Name))
            {
                bool isTransient = transientPaths.Any(transientPath => string.Equals(transientPath.Id, path.Id, StringComparison.OrdinalIgnoreCase));
                PathModelHeader rowPath = IsCurrentPath(path.Id)
                    ? currentPathModel
                    : transientPaths.FirstOrDefault(transientPath => string.Equals(transientPath.Id, path.Id, StringComparison.OrdinalIgnoreCase)) ?? path;
                bool hasUnsavedChanges = isTransient || (IsCurrentPath(path.Id) && currentPathHasUnsavedChanges);
                builder.Add(new TrainPathListRow(rowPath.Id, rowPath.Name, rowPath.ValidationState, hasUnsavedChanges));
            }

            return builder.ToImmutable();
        }

        private static ImmutableArray<TrainPathNodeRow> BuildAuthoredNodes(PathModel pathModel, PathRouteResolution resolution)
        {
            if (pathModel == null)
                return ImmutableArray<TrainPathNodeRow>.Empty;

            ImmutableArray<TrainPathNodeRow>.Builder builder = ImmutableArray.CreateBuilder<TrainPathNodeRow>(pathModel.PathNodes.Length);
            for (int i = 0; i < pathModel.PathNodes.Length; i++)
            {
                PathNode node = pathModel.PathNodes[i];
                string validation = string.Join("; ", resolution?.Diagnostics
                    .Where(diagnostic => diagnostic.NodeIndex == i || diagnostic.FromNodeIndex == i || diagnostic.ToNodeIndex == i)
                    .Select(diagnostic => diagnostic.Message) ?? Enumerable.Empty<string>());
                builder.Add(new TrainPathNodeRow(i, node.NodeType, string.IsNullOrEmpty(validation), node.NodeIndex,
                    node.NextMainNode, node.NextSidingNode, PathWaitOperationCodec.GetNullableLegacyWaitCode(node.WaitInfo),
                    validation, null, null, null));
            }

            return builder.ToImmutable();
        }

        private static TrainPathDiagnosticRow? FindDiagnosticRow(ImmutableArray<TrainPathDiagnosticRow> diagnostics, PathRouteDiagnostic diagnostic)
        {
            if (diagnostic == null)
                return null;

            foreach (TrainPathDiagnosticRow row in diagnostics)
            {
                if (row.Code == diagnostic.Code
                    && row.NodeIndex == diagnostic.NodeIndex
                    && row.FromNodeIndex == diagnostic.FromNodeIndex
                    && row.ToNodeIndex == diagnostic.ToNodeIndex)
                {
                    return row;
                }
            }

            return null;
        }

        private static ImmutableArray<TrainPathNodeRow> BuildNodes(TrainPathBase currentPath)
        {
            if (currentPath == null)
                return ImmutableArray<TrainPathNodeRow>.Empty;

            ImmutableArray<TrainPathNodeRow>.Builder builder = ImmutableArray.CreateBuilder<TrainPathNodeRow>();
            for (int i = 0; i < currentPath.PathPoints.Count; i++)
            {
                TrainPathPointBase item = currentPath.PathPoints[i];
                PathNodeInvalidReasons validationResult = item.ValidationResult;
                TrackDistanceDiagnostic nearestTrackDistance = item.NearestTrackDistance;
                builder.Add(new TrainPathNodeRow(i, item.NodeType, validationResult == PathNodeInvalidReasons.None,
                    item.NodeIndex, item.NextMainNode, item.NextSidingNode, PathWaitOperationCodec.GetNullableLegacyWaitCode(item.WaitInfo),
                    validationResult == PathNodeInvalidReasons.None ? null : validationResult.ToString(),
                    nearestTrackDistance?.TrackNodeIndex, nearestTrackDistance?.TrackVectorSectionIndex, nearestTrackDistance?.DistanceMeters));
            }
            return builder.ToImmutable();
        }

        // Flattens the ambiguous spans of the current path into selectable candidate rows. Runs on the game
        // thread as part of the snapshot capture, so the view model never touches resolver state directly.
        private static ImmutableArray<TrainPathRouteCandidateRow> BuildRouteCandidates(PathEditor pathEditor)
        {
            if (pathEditor == null)
                return ImmutableArray<TrainPathRouteCandidateRow>.Empty;

            ImmutableArray<TrainPathRouteCandidateRow>.Builder builder = ImmutableArray.CreateBuilder<TrainPathRouteCandidateRow>();
            foreach (ResolvedPathSpan span in pathEditor.GetAmbiguousSpans())
            {
                for (int i = 0; i < span.Candidates.Length; i++)
                {
                    string route = string.Join(" - ", span.Candidates[i].RouteNodeIndexes);
                    builder.Add(new TrainPathRouteCandidateRow(span.FromNodeIndex, span.ToNodeIndex, i,
                        $"Nodes {span.FromNodeIndex}-{span.ToNodeIndex}, candidate {i + 1}: {route}"));
                }
            }
            return builder.ToImmutable();
        }

        private ImmutableArray<ToolWindowRow> BuildMetadata(PathEditor pathEditor, TrainPathBase currentPath, PathModel currentPathModel, bool isRepairMode)
        {
            PathModel pathModel = currentPath?.PathModel ?? currentPathModel;
            if (pathModel == null)
                return ImmutableArray<ToolWindowRow>.Empty;

            ITrainPathToolingContext toolingContext = toolingContextAccessor();
            bool metricUnits = toolingContext?.UseMetricUnits ?? true;
            ImmutableArray<ToolWindowRow>.Builder builder = ImmutableArray.CreateBuilder<ToolWindowRow>();
            builder.Add(new ToolWindowRow { Name = "Editor Mode", Value = isRepairMode ? "Repair" : "Normal", Color = isRepairMode ? DrawingColor.OrangeRed : null, Bold = isRepairMode });
            builder.Add(new ToolWindowRow { Name = "Path ID", Value = pathModel.Id });
            if (currentPath != null)
            {
                builder.Add(new ToolWindowRow { Name = "Path Length", Value = FormatStrings.FormatDistanceDisplay(currentPath.Length, metricUnits, 1000) });
                builder.AddRange(BuildEditorStateMetadata(currentPath));
            }
            else
            {
                builder.Add(new ToolWindowRow { Name = "Authored Node Count", Value = pathModel.PathNodes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                builder.Add(new ToolWindowRow { Name = "Runtime Route", Value = "Not constructed", Color = DrawingColor.OrangeRed, Bold = true });
            }
            builder.AddRange(BuildEditorHistoryMetadata(pathEditor?.CanUndo == true, pathEditor?.CanRedo == true));
            return builder.ToImmutable();
        }

        internal static ImmutableArray<ToolWindowRow> BuildEditorHistoryMetadata(bool canUndo, bool canRedo)
        {
            return ImmutableArray.Create(
                new ToolWindowRow { Name = "Can Undo", Value = FormatStrings.FormatYesNo(canUndo) },
                new ToolWindowRow { Name = "Can Redo", Value = FormatStrings.FormatYesNo(canRedo) });
        }

        internal static ImmutableArray<ToolWindowRow> BuildEditorStateMetadata(TrainPathBase currentPath)
        {
            if (currentPath == null)
                return ImmutableArray<ToolWindowRow>.Empty;

            bool hasEnd = currentPath.PathPoints.Any(point => point.NodeType.Includes(PathNodeType.End));
            bool hasBrokenNodes = currentPath.PathPoints.Any(point => point.ValidationResult != PathNodeInvalidReasons.None);
            bool hasPassingPaths = currentPath.PathPoints.Any(point => point.NextSidingNode >= 0);
            bool hasWaitNodes = currentPath.PathPoints.Any(point => point.NodeType.Includes(PathNodeType.Wait) || point.WaitInfo != null);
            bool hasReversalNodes = currentPath.PathPoints.Any(point => point.NodeType.Includes(PathNodeType.Reversal));

            ImmutableArray<ToolWindowRow>.Builder builder = ImmutableArray.CreateBuilder<ToolWindowRow>();
            builder.Add(new ToolWindowRow { Name = "Node Count", Value = currentPath.PathPoints.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            builder.Add(new ToolWindowRow { Name = "Has End", Value = FormatStrings.FormatYesNo(hasEnd) });
            builder.Add(new ToolWindowRow { Name = "Has Broken Nodes", Value = FormatStrings.FormatYesNo(hasBrokenNodes), Color = hasBrokenNodes ? DrawingColor.OrangeRed : null, Bold = hasBrokenNodes });
            builder.Add(new ToolWindowRow { Name = "Has Passing Paths", Value = FormatStrings.FormatYesNo(hasPassingPaths) });
            builder.Add(new ToolWindowRow { Name = "Has Wait Nodes", Value = FormatStrings.FormatYesNo(hasWaitNodes) });
            builder.Add(new ToolWindowRow { Name = "Has Reversal Nodes", Value = FormatStrings.FormatYesNo(hasReversalNodes) });
            return builder.ToImmutable();
        }

        internal static ImmutableArray<TrainPathDiagnosticRow> BuildResolverDiagnostics(PathRouteResolution resolution)
            => BuildDiagnosticRows(resolution?.Diagnostics ?? ImmutableArray<PathRouteDiagnostic>.Empty, null);

        private ImmutableArray<TrainPathDiagnosticRow> BuildDiagnostics(PathRouteResolution resolution, PathEditor pathEditor)
        {
            IEnumerable<PathRouteDiagnostic> diagnostics = resolution?.Diagnostics ?? ImmutableArray<PathRouteDiagnostic>.Empty;
            diagnostics = diagnostics.Concat(pathEditor.GetSimulatorEventDiagnostics());
            if (blockedSaveValidation != null)
                diagnostics = diagnostics.Concat(blockedSaveValidation.Diagnostics);

            return BuildDiagnosticRows(diagnostics.DistinctBy(diagnostic =>
                (diagnostic.Code, diagnostic.NodeIndex, diagnostic.FromNodeIndex, diagnostic.ToNodeIndex)), pathEditor);
        }

        private static ImmutableArray<TrainPathDiagnosticRow> BuildDiagnosticRows(IEnumerable<PathRouteDiagnostic> diagnostics, PathEditor pathEditor)
        {
            ImmutableArray<TrainPathDiagnosticRow>.Builder builder = ImmutableArray.CreateBuilder<TrainPathDiagnosticRow>();
            foreach (PathRouteDiagnostic diagnostic in diagnostics)
            {
                (string message, string action) = TranslateSimulatorEventDiagnostic(diagnostic);
                builder.Add(new TrainPathDiagnosticRow(diagnostic.Severity, diagnostic.Code, message,
                    diagnostic.NodeIndex, diagnostic.FromNodeIndex, diagnostic.ToNodeIndex, action,
                    diagnostic.NodeIndex >= 0 && pathEditor?.CanRepairNode(diagnostic.NodeIndex) == true));
            }

            return builder.ToImmutable();
        }

        private string BuildBlockedSaveFeedback()
        {
            PathRouteDiagnostic diagnostic = blockedSaveValidation?.HighestActionableDiagnostic;
            if (diagnostic == null || !IsSimulatorEventDiagnostic(diagnostic.Code))
                return blockedSaveValidation?.FailureMessage;

            (string message, string action) = TranslateSimulatorEventDiagnostic(diagnostic);
            return string.IsNullOrWhiteSpace(action) ? message : $"{message} {action}";
        }

        private static bool IsSimulatorEventDiagnostic(PathRouteDiagnosticCode code) => code is
            PathRouteDiagnosticCode.UnsupportedFirstMainEvent or PathRouteDiagnosticCode.UnsupportedJunctionEvent
            or PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal or PathRouteDiagnosticCode.UnsupportedPassingInteriorEvent
            or PathRouteDiagnosticCode.UnsupportedProjectedMainEvent
            or PathRouteDiagnosticCode.MultipleReversalsInContinuousVector;

        private static (string Message, string Action) TranslateSimulatorEventDiagnostic(PathRouteDiagnostic diagnostic)
        {
            // An unmapped generated index must not be presented as an authored node index.
            if (diagnostic.NodeIndex < 0 || !IsSimulatorEventDiagnostic(diagnostic.Code))
                return (diagnostic.Message, diagnostic.SuggestedAction);

            (string message, string action) = diagnostic.Code switch
            {
                PathRouteDiagnosticCode.UnsupportedFirstMainEvent =>
                    (CatalogManager.Catalog.GetString("Unsupported wait/reverse event at first main node; the circuit consumer skips this event."),
                     CatalogManager.Catalog.GetString("Place the wait or reversal after the first main node.")),
                PathRouteDiagnosticCode.UnsupportedJunctionEvent or PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal =>
                    (CatalogManager.Catalog.GetString("Unsupported junction or combined wait/reverse event at node {0}."),
                     CatalogManager.Catalog.GetString("Place a single wait or reversal on an ordinary main-path node.")),
                PathRouteDiagnosticCode.UnsupportedPassingInteriorEvent =>
                    (CatalogManager.Catalog.GetString("Unsupported siding event at node {0}; branch waits/reversals cannot be preserved."),
                     CatalogManager.Catalog.GetString("Place the event on the main path outside the passing interior.")),
                PathRouteDiagnosticCode.MultipleReversalsInContinuousVector =>
                    (CatalogManager.Catalog.GetString("Multiple reversals in one continuous vector occurrence at node {0}; the circuit consumer cannot preserve every leg."),
                     CatalogManager.Catalog.GetString("Separate successive reversals with a junction before using the path in Simulator.")),
                PathRouteDiagnosticCode.UnsupportedProjectedMainEvent =>
                    (CatalogManager.Catalog.GetString("Siding projection changes branch participation in main event at node {0} in the common prefix or suffix."),
                     CatalogManager.Catalog.GetString("Place the wait or reversal outside the common passing prefix or suffix.")),
                _ => (diagnostic.Message, diagnostic.SuggestedAction),
            };
            return (string.Format(CultureInfo.CurrentCulture, message, diagnostic.NodeIndex), action);
        }

        /// <summary>
        /// Invalidates the cached path list so the next refresh re-queries the route. Called on the game
        /// thread when the route/path editor availability changes.
        /// </summary>
        internal void InvalidatePaths()
        {
            ClearBlockedSaveFeedback();
            cachedPaths = ImmutableArray<PathModelHeader>.Empty;
            cachedComparisons = ImmutableArray<TrainPathComparisonRow>.Empty;
            cachedCompositionSources = ImmutableArray<TrainPathCompositionSourceRow>.Empty;
            isAppendingSavedPath = false;
            transientPaths.Clear();
            lastPathId = null;
            lastNodeCount = -1;
            lastSnapshotVersion = -1;
            snapshot = TrainPathSnapshot.Empty;
            MarkDirty();
        }

        /// <summary>
        /// Updates the cached route path list without blocking snapshot refresh. Called on the game thread
        /// after route path loading completes.
        /// </summary>
        internal void UpdatePaths(ImmutableArray<PathModelHeader> paths)
        {
            cachedPaths = paths.IsDefault ? ImmutableArray<PathModelHeader>.Empty : paths;
            MarkDirty();
        }

        /// <summary>Removes transient identities replaced by a successful persisted save.</summary>
        internal bool CompleteSavedPath(string sourcePathId, string savedPathId, PathModel savedModel, string successMessage)
        {
            ArgumentNullException.ThrowIfNull(savedModel);
            ArgumentException.ThrowIfNullOrWhiteSpace(successMessage);

            if (!ReferenceEquals(pathEditorAccessor()?.TryCaptureCurrentPathModel(), savedModel))
                return false;

            if (!string.IsNullOrWhiteSpace(sourcePathId))
                transientPaths.Remove(sourcePathId);

            if (!string.IsNullOrWhiteSpace(savedPathId))
                transientPaths.Remove(savedPathId);

            ClearBlockedSaveFeedback();
            PublishCommandResult(PathEditorCommandResult.Succeeded(successMessage, pathEditorAccessor()?.TryCaptureCurrentPathModel()));
            MarkDirty();
            return true;
        }

        // Preserves in-memory edits of the path being left behind, so switching paths does not discard them.
        // Only paths with pending edits are captured: merely browsing must not turn every visited path into a
        // transient (and therefore 'unsaved') one.
        internal void CaptureTransientCurrentPath()
        {
            PathEditor pathEditor = pathEditorAccessor();
            if (pathEditor?.HasUnsavedChanges != true)
                return;

            PathModel currentModel = NormalizeTransientPathModel(pathEditor.TryCaptureCurrentPathModel());
            if (currentModel == null || string.IsNullOrWhiteSpace(currentModel.Id))
                return;

            transientPaths[currentModel.Id] = pathEditor.CaptureTransientDraft(currentModel);
        }

        private PathModel NormalizeTransientPathModel(PathModel pathModel)
        {
            if (pathModel == null)
                return null;

            ITrainPathToolingContext toolingContext = toolingContextAccessor();
            PathValidationState validationState = PathEditor.ResolveValidationState(pathModel, toolingContext?.TrackWorld);
            return pathModel.ValidationState == validationState ? pathModel : pathModel with { ValidationState = validationState };
        }

        /// <summary>
        /// Marks the current train-path snapshot stale after editor mutations that may not change path id or
        /// node count, such as node validity/type or metadata changes.
        /// </summary>
        internal void MarkDirty()
        {
            snapshotVersion++;
        }
    }
}
