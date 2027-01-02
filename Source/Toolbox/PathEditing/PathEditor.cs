using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Input;
using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Models.Shim;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime;
using FreeTrainSimulator.Runtime.Track;

using GetText;
using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Toolbox.PathEditing
{

    internal sealed partial class PathEditor : PathEditorBase
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(PathEditor));

        [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "Failed to initialize path editor.")]
        private static partial void LogPathEditorInitializationFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Path editor opened path '{PathId}' in repair mode because the path content has fatal route diagnostics.")]
        private static partial void LogPathOpenedInRepairMode(ILogger logger, string pathId);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Cannot materialize pending route candidate preview: {Reason}")]
        private static partial void LogPendingRouteCandidatePreviewFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 4, Level = LogLevel.Error, SkipEnabledCheck = true, Message = "Cannot evaluate passing-branch preview.")]
        private static partial void LogPassingBranchPreviewEvaluationFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 5, Level = LogLevel.Warning, SkipEnabledCheck = true, Message = "Cannot resolve passing-branch preview.")]
        private static partial void LogPassingBranchPreviewResolutionFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 6, Level = LogLevel.Warning, SkipEnabledCheck = true, Message = "Cannot resolve path preview.")]
        private static partial void LogPathPreviewResolutionFailed(ILogger logger, Exception exception);

        [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Validated {RevalidatedCount} path(s) for route '{RouteId}'; {InvalidCount} invalid.")]
        private static partial void LogPathsRevalidated(ILogger logger, int revalidatedCount, string routeId, int invalidCount);

        [LoggerMessage(EventId = 8, Level = LogLevel.Warning, Message = "Cannot finish path: {Reason}")]
        private static partial void LogPathFinishFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 9, Level = LogLevel.Warning, Message = "Cannot commit moved path node: {Reason}")]
        private static partial void LogMovedPathNodeCommitFailed(ILogger logger, string reason);

        [LoggerMessage(EventId = 10, Level = LogLevel.Warning, SkipEnabledCheck = true, Message = "Cannot capture train path undo snapshot because the current path is invalid. {SnapshotContext}")]
        private static partial void LogUndoSnapshotCaptureFailed(ILogger logger, string snapshotContext, Exception exception);

        internal const string NewPathId = "<New Path>";

        private readonly UserCommandController<UserCommand> userCommandController;
        private readonly Action<UserCommandArgs, Microsoft.Xna.Framework.GameTime, KeyModifiers> pointerReleaseHandler;
        private readonly Action<UserCommandArgs, Microsoft.Xna.Framework.GameTime, KeyModifiers> pointerDragHandler;
        private readonly Func<Action, Task> interactivePreviewDispatcher;
        private readonly Func<Func<Task>, Task> interactivePreviewRunner;
        private readonly Func<Func<bool>, Task<bool>> pathLoadCommitDispatcher;
        private readonly IPathEditorContext editorContext;
        private readonly Stack<PathModel> undoHistory = new Stack<PathModel>();
        private readonly Stack<PathModel> redoHistory = new Stack<PathModel>();
        private long editRevision;
        private long pathLifetime;
        // One resolution per path model instance, shared by the persisted validation state and by consumers such
        // as the train path tool window, so an edit resolves the path exactly once.
        private readonly PathRouteResolutionCache resolutionCache = new PathRouteResolutionCache();
        private PathModel simulatorEventDiagnosticsModel;
        private ImmutableArray<PathRouteDiagnostic> simulatorEventDiagnostics = ImmutableArray<PathRouteDiagnostic>.Empty;
        private PathModel simulatorEventCapabilityModel;
        private readonly Dictionary<(int NodeIndex, bool Reversal), bool> simulatorEventCapabilities = new Dictionary<(int, bool), bool>();
        private PathModel passingBranchCapabilityModel;
        private ImmutableDictionary<int, (bool CanBegin, bool CanRemove)> passingBranchCapabilities =
            ImmutableDictionary<int, (bool CanBegin, bool CanRemove)>.Empty;
        private PathModel reverseSourceModel;
        private TrackWorld reverseTrackWorld;
        private PathEditResult reversePathResult;
        private const string reverseUnavailableMessage = "Reverse Path is unavailable during repair, placement, route selection, or saving.";
        private const string reverseRouteRequiredMessage = "Reverse Path requires an unambiguous route with exactly reversed track edges and matching anchors.";
        private const string reverseSaveRequiredMessage = "Reverse Path requires both directions to pass normal save validation.";
        private const string combineUnavailableMessage = "Combine Paths is unavailable during repair, placement, route selection, or saving.";
        internal const string CombineSourceChangedMessage = "The selected paths or editor changed while loading. Select two saved paths again to retry.";
        private const long DoubleClickIntervalMilliseconds = 500;
        private PathModelHeader path;
        private PathModel currentPathModel;
        private PathModel openedImport;
        private readonly RouteModel routeData;

        internal TrackWorld RuntimeTrackWorld => TrackWorld;

        /// <summary>Monotonic lifetime/edit witness, including load commit and undo back to a captured model.</summary>
        internal long CompositionRevision => PathLifetime + editRevision;

        /// <summary>
        /// Ownership witness for one loaded path, independent of edits and undo/redo. Invalidated at load
        /// request and successful commit (including unload), New/Combine, and Stop; never derived from path identity.
        /// Atomic reads also cover captures while an asynchronous load is awaiting its owner-thread commit.
        /// </summary>
        internal long PathLifetime => Volatile.Read(ref pathLifetime);

        /// <summary>Whether this editor has permanently stopped admitting path commands.</summary>
        internal bool IsStopped => stopped;

        private bool editorDragged;
        private bool stopped;
        private long lastRoutePointClickTick;
        private int movingNodeIndex = -1;
        private PathModel moveSourceModel;
        private PathModel routeAuthoringModel;
        private PathModel movePreviewAuthoringModel;
        private PathModel movePreviewModel;
        private PathNode movePreviewAnchor;
        private PathNode resolvingPreviewAnchor;
        private PathSpanCommitResult movePreviewSpanCommit;
#pragma warning disable CA2213 // Disposal is owned by the preview task continuation after token use has completed.
        private CancellationTokenSource interactivePreviewCancellation;
#pragma warning restore CA2213
        private Task interactivePreviewTask = Task.CompletedTask;
        private int interactivePreviewGeneration;
        private int pathLoadGeneration;
        private PathEditorPlacementMode placementMode;
        private bool placementSourceEditMode;
        private bool placementSourceUnsavedChanges;
        private int pendingViaNodeIndex = -1;
        private PathModel pendingViaSourceModel;
        private bool pendingViaSourceEditMode;
        private bool pendingViaSourceUnsavedChanges;
        private PendingAmbiguousSpanCommit pendingAmbiguousSpanCommit;
        private int previewedRouteCandidateFromNodeIndex = -1;
        private int previewedRouteCandidateIndex = -1;
        private bool unsavedChanges;
        private PathSaveOperation activeSaveOperation;
        private bool repairMode;
        private PathNode selectedAuthoredNode;
        private int selectedAuthoredNodeIndex = -1;
        private int pendingPassingBranchStartNodeIndex = -1;
        private PathModel pendingPassingBranchSourceModel;
        private PendingPassingBranchCandidate pendingPassingBranchCandidate;
        private PendingGuidedPassingBranch pendingGuidedPassingBranch;
        private long passingBranchInteractionRevision;

        /// <summary>Monotonic witness for queued passing-branch commands, including previews and cancellation.</summary>
        internal long PassingBranchInteractionRevision => passingBranchInteractionRevision;

        private static PathRouteResolverOptions GuidedPassingOptions { get; } = PathRouteResolverOptions.Default with
        {
            AllowMainRouteFirstTieBreaking = true,
        };

        public string PathId => path?.Id;

        public bool CanUndo => !stopped && undoHistory.Count > 0 && !HasPendingRouteCandidateInteraction;

        public bool CanRedo => !stopped && redoHistory.Count > 0 && !HasPendingRouteCandidateInteraction;

        public PathEditorPlacementMode PlacementMode => placementMode;

        public bool IsPlacementActive => placementMode != PathEditorPlacementMode.None;

        public bool IsMovingNode => placementMode == PathEditorPlacementMode.MoveNode && movingNodeIndex >= 0;

        public bool IsPlacingStartAnchor => placementMode == PathEditorPlacementMode.StartAnchor;

        public bool IsPlacingEndAnchor => placementMode == PathEditorPlacementMode.EndAnchor;

        public bool IsBuildingRoute => placementMode == PathEditorPlacementMode.BuildRoute;

        /// <summary>Whether route building can finish at an authored end without a pending route interaction.</summary>
        public bool CanFinishPath => IsBuildingRoute && !HasPendingRouteCandidateInteraction
            && currentPathModel != null && HasFlag(currentPathModel, PathNodeType.End);

        public bool CanCommitMoveNode => IsMovingNode && movePreviewModel != null;

        public bool CanCommitPlacement => IsPlacingPassingBranchVia
            ? pendingGuidedPassingBranch?.TentativeModel != null
            : IsPlacementActive && movePreviewModel != null;

        /// <summary>Whether the one private passing-branch via is being placed or confirmed.</summary>
        public bool IsPlacingPassingBranchVia => placementMode == PathEditorPlacementMode.PassingBranchVia;

        public bool HasUnsavedChanges => unsavedChanges;

        /// <summary>Whether the authored model has fatal resolver diagnostics and is loaded without runtime route state.</summary>
        public bool IsRepairMode => repairMode;

        /// <summary>Index of the selected authored node, including while no runtime path is constructed.</summary>
        public int SelectedAuthoredNodeIndex => selectedAuthoredNodeIndex;

        /// <summary>Whether persistence is currently running for the captured editor model.</summary>
        public bool IsSaveInProgress => activeSaveOperation != null;

        /// <summary><see langword="true"/> when the editor contains the unsaved path created by New Path.</summary>
        public bool IsNewPath => string.Equals(currentPathModel?.Id, NewPathId, StringComparison.Ordinal);

        /// <summary>Whether a tentative main-route mutation is awaiting explicit ambiguous-span choices.</summary>
        public bool HasPendingAmbiguousSpanCommit => pendingAmbiguousSpanCommit != null;

        /// <summary>Authored start index of the explicitly previewed main or passing candidate span, or -1 when none is selected.</summary>
        public int PreviewedRouteCandidateFromNodeIndex => previewedRouteCandidateFromNodeIndex;

        /// <summary>Index within the previewed span, or -1 when no candidate was explicitly previewed. Automatic composite previews do not select a candidate.</summary>
        public int PreviewedRouteCandidateIndex => previewedRouteCandidateIndex;

        public bool IsSelectingPassingBranchRejoin => pendingPassingBranchStartNodeIndex >= 0;

        public bool HasPendingPassingBranchCandidate => pendingPassingBranchCandidate != null
            || pendingGuidedPassingBranch != null && !IsPlacingPassingBranchVia;

        private bool HasPendingRouteCandidateInteraction => pendingAmbiguousSpanCommit != null || pendingPassingBranchStartNodeIndex >= 0
            || pendingPassingBranchCandidate != null || pendingGuidedPassingBranch != null || IsChoosingPathCombination;

        /// <summary>Whether the session owns an exclusive, non-mutating whole-path combination preview.</summary>
        internal bool IsChoosingPathCombination { get; private set; }

        public PassingBranchAuthoringPhase PassingBranchPhase => IsPlacingPassingBranchVia
            ? pendingGuidedPassingBranch?.TentativeModel == null ? PassingBranchAuthoringPhase.PlacingVia : PassingBranchAuthoringPhase.ConfirmingVia
            : HasPendingPassingBranchCandidate
            ? PassingBranchAuthoringPhase.SelectingCandidate
            : pendingPassingBranchStartNodeIndex >= 0
                ? PassingBranchAuthoringPhase.SelectingRejoin
                : PassingBranchAuthoringPhase.Idle;

        public bool CanBeginPassingBranch(int nodeIndex)
        {
            PathModel model = TryGetEditablePathModel();
            return !stopped && !IsSaveInProgress && !repairMode && !IsPlacementActive
                && pendingPassingBranchStartNodeIndex < 0 && !HasPendingRouteCandidateInteraction
                && GetPassingBranchCapabilities(model, nodeIndex).CanBegin;
        }

        private (bool CanBegin, bool CanRemove) GetPassingBranchCapabilities(PathModel model, int nodeIndex)
        {
            if (model == null || model.PathNodes.IsDefaultOrEmpty || nodeIndex < 0 || nodeIndex >= model.PathNodes.Length
                || model.PathNodes[nodeIndex] == null
                || model.PathNodes[nodeIndex].NextMainNode == -1 && model.PathNodes[nodeIndex].NextSidingNode == -1)
                return (false, false);

            if (!ReferenceEquals(model, passingBranchCapabilityModel))
            {
                passingBranchCapabilities = PathModelEditor.GetPassingBranchCapabilities(model);
                passingBranchCapabilityModel = model;
            }

            return passingBranchCapabilities.TryGetValue(nodeIndex, out var capabilities) ? capabilities : (false, false);
        }

        public bool CanCompletePassingBranch(int nodeIndex)
        {
            PathModel model = TryGetEditablePathModel();
            return !repairMode && !IsPlacementActive && pendingPassingBranchStartNodeIndex >= 0 && pendingAmbiguousSpanCommit == null
                && pendingPassingBranchCandidate == null && pendingGuidedPassingBranch == null
                && ReferenceEquals(model, pendingPassingBranchSourceModel)
                && model != null && EvaluatePassingBranchCompletion(model, pendingPassingBranchStartNodeIndex, nodeIndex).CanComplete;
        }

        /// <summary>Whether a structural rejoin can begin guided via placement without cheapest-route materialization.</summary>
        public bool CanRejoinPassingBranchWithVia(int nodeIndex)
        {
            PathModel model = TryGetEditablePathModel();
            return !repairMode && !IsPlacementActive && pendingPassingBranchStartNodeIndex >= 0
                && pendingPassingBranchCandidate == null && pendingGuidedPassingBranch == null
                && model != null && ReferenceEquals(model, pendingPassingBranchSourceModel)
                && PathModelEditor.CreatePassingBranch(model, pendingPassingBranchStartNodeIndex, nodeIndex).Success;
        }

        public bool CanCancelPassingBranch => PassingBranchPhase != PassingBranchAuthoringPhase.Idle;

        public bool CanRemovePassingBranch(int nodeIndex)
        {
            PathModel model = TryGetEditablePathModel();
            return !stopped && !IsSaveInProgress && !repairMode && !IsPlacementActive && pendingPassingBranchCandidate == null
                && !HasPendingRouteCandidateInteraction && GetPassingBranchCapabilities(model, nodeIndex).CanRemove;
        }

        public bool CanCancelPathInteraction => IsPlacementActive || pendingAmbiguousSpanCommit != null
            || PassingBranchPhase != PassingBranchAuthoringPhase.Idle || previewedRouteCandidateFromNodeIndex >= 0 || IsChoosingPathCombination;

        public ImmutableArray<ResolvedPathSpan> PendingAmbiguousSpans => pendingAmbiguousSpanCommit?.AmbiguousSpans
            ?? ImmutableArray<ResolvedPathSpan>.Empty;

        internal event EventHandler<PathEditorChangedEventArgs> OnPathChanged;

        internal event EventHandler<PathEditorChangedEventArgs> OnPathUpdated;

        internal PathEditor(IPathEditorContext editorContext) : base(editorContext)
        {
            this.editorContext = editorContext;
            routeData = (editorContext as ToolboxContent)?.RuntimeData.RouteData;
            pathLoadCommitDispatcher = commit => Task.FromResult(commit());
            interactivePreviewRunner = action => action();
        }

        internal PathEditor(IPathEditorContext editorContext, UserCommandController<UserCommand> userCommandController, Action<Action> interactivePreviewDispatcher, Func<Func<bool>, Task<bool>> pathLoadCommitDispatcher) :
            this(editorContext, userCommandController, action =>
            {
                interactivePreviewDispatcher(action);
                return Task.CompletedTask;
            }, pathLoadCommitDispatcher)
        {
            ArgumentNullException.ThrowIfNull(interactivePreviewDispatcher);
        }

        internal PathEditor(IPathEditorContext editorContext, UserCommandController<UserCommand> userCommandController, Func<Action, Task> interactivePreviewDispatcher, Func<Func<bool>, Task<bool>> pathLoadCommitDispatcher) :
            this(editorContext, userCommandController, interactivePreviewDispatcher, pathLoadCommitDispatcher, action => action())
        {
        }

        internal PathEditor(IPathEditorContext editorContext, UserCommandController<UserCommand> userCommandController, Func<Action, Task> interactivePreviewDispatcher,
            Func<Func<bool>, Task<bool>> pathLoadCommitDispatcher, Func<Func<Task>, Task> interactivePreviewRunner) :
            base(editorContext)
        {
            this.editorContext = editorContext;
            routeData = (editorContext as ToolboxContent)?.RuntimeData.RouteData;
            this.userCommandController = userCommandController;
            this.interactivePreviewDispatcher = interactivePreviewDispatcher ?? throw new ArgumentNullException(nameof(interactivePreviewDispatcher));
            this.pathLoadCommitDispatcher = pathLoadCommitDispatcher ?? throw new ArgumentNullException(nameof(pathLoadCommitDispatcher));
            this.interactivePreviewRunner = interactivePreviewRunner ?? throw new ArgumentNullException(nameof(interactivePreviewRunner));
            // Retain the exact controller delegates so disposal removes them rather than newly compiled adapters.
            pointerReleaseHandler = (args, _, modifiers) => MouseReleasedLeft(args, modifiers);
            pointerDragHandler = (args, _, modifiers) => MouseDragged(args, modifiers);
            userCommandController.AddEvent(CommonUserCommand.PointerPressed, MousePressedLeft);
            userCommandController.AddEvent(CommonUserCommand.PointerReleased, pointerReleaseHandler);
            userCommandController.AddEvent(CommonUserCommand.PointerDragged, pointerDragHandler);
        }

        protected override void Dispose(bool disposing)
        {
            Stop();
            base.Dispose(disposing);
        }

        internal void Stop()
        {
            if (stopped)
                return;

            stopped = true;
            PointerInputEnabled = false;
            _ = Interlocked.Increment(ref pathLifetime);
            _ = Interlocked.Increment(ref pathLoadGeneration);
            ClearTransientPathInteractionState();
            userCommandController?.RemoveEvent(CommonUserCommand.PointerPressed, MousePressedLeft);
            userCommandController?.RemoveEvent(CommonUserCommand.PointerReleased, pointerReleaseHandler);
            userCommandController?.RemoveEvent(CommonUserCommand.PointerDragged, pointerDragHandler);
        }

        public async Task<bool> InitializePathAsync(PathModelHeader path, CancellationToken cancellationToken)
        {
            if (stopped)
                return false;

            int loadGeneration = BeginPathLoad();
            try
            {
                TransientPathDraft draft = path as TransientPathDraft;
                PathModel pathModel = draft?.Model ?? path as PathModel;
                if (path != null && pathModel == null)
                {
                    // The handler caches this read for other consumers; only this editor's wait is cancelable.
                    pathModel = await path.GetExtended(CancellationToken.None).AsTask().WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                return OwnsPathLoad(loadGeneration) && await pathLoadCommitDispatcher(() => CommitPathLoad(path, pathModel, loadGeneration)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException)
            {
                if (!OwnsPathLoad(loadGeneration))
                    return false;

                LogPathEditorInitializationFailed(Logger, ex);
                return false;
            }
        }

        private bool CommitPathLoad(PathModelHeader requestedPath, PathModel pathModel, int loadGeneration)
        {
            if (!OwnsPathLoad(loadGeneration))
                return false;

            openedImport = requestedPath is TransientPathDraft draft
                ? draft.OpenedImport
                : pathModel?.Imported == true ? pathModel with { } : null;
            pathModel = NormalizeEditorPathModel(pathModel);
            path = pathModel ?? requestedPath;
            currentPathModel = pathModel;
            ClearAuthoredNodeSelection();
            ClearHistory();
            unsavedChanges = false;
            if (pathModel != null && !CanInitializePath(pathModel, TrackWorld, out PathRouteResolution resolution))
            {
                repairMode = true;
                ClearRuntimePathState(true);
                LogPathOpenedInRepairMode(Logger, requestedPath.Id);
            }
            else
            {
                repairMode = false;
                InitializePathModel(pathModel);
            }

            // Publish only after the new state is installed, invalidating captures made during the load.
            _ = Interlocked.Increment(ref pathLifetime);
            OnPathChanged?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        internal static bool CanInitializePath(PathModel pathModel, out PathRouteResolution resolution)
        {
            return CanInitializePath(pathModel, RuntimeDataResolver.Instance.TrackWorld, out resolution);
        }

        internal static bool CanInitializePath(PathModel pathModel, TrackWorld trackWorld, out PathRouteResolution resolution)
        {
            ArgumentNullException.ThrowIfNull(pathModel);

            resolution = PathRouteResolver.Resolve(pathModel, trackWorld, CancellationToken.None);
            return resolution.HighestSeverity < PathRouteDiagnosticSeverity.Fatal;
        }

        // Resolves the model against the track and reports its validation state. A path is Valid when it resolves
        // without error or fatal diagnostics; warnings (e.g. ambiguity) are still considered valid, matching
        // PathRouteResolution.IsValid. This is the single source of truth for the persisted PathModelHeader.ValidationState.
        internal static PathValidationState ResolveValidationState(PathModel pathModel, TrackWorld trackWorld)
        {
            ArgumentNullException.ThrowIfNull(pathModel);

            return ResolveValidationState(PathRouteResolver.Resolve(pathModel, trackWorld, CancellationToken.None));
        }

        // Maps an already computed resolution onto the persisted validation state, so callers holding a
        // resolution do not have to resolve again.
        internal static PathValidationState ResolveValidationState(PathRouteResolution resolution)
        {
            ArgumentNullException.ThrowIfNull(resolution);

            return resolution.HighestSeverity < PathRouteDiagnosticSeverity.Error ? PathValidationState.Valid : PathValidationState.Invalid;
        }

        /// <summary>
        /// Returns the resolution of <paramref name="pathModel"/>, reusing the editor's cached resolution when it
        /// was already resolved. Lets consumers show route diagnostics without resolving the path again.
        /// </summary>
        internal PathRouteResolution ResolveCurrent(PathModel pathModel)
        {
            return resolutionCache.Resolve(pathModel, TrackWorld);
        }

        public void InitializeNewPath()
        {
            if (stopped)
                return;

            _ = BeginPathLoad();
            openedImport = null;
            PathModel newPath = new PathModel()
            {
                Id = NewPathId,
                Name = NewPathId,
                Start = "Start",
                End = "End",
                PlayerPath = true,
            };
            path = newPath;
            currentPathModel = newPath;
            repairMode = false;
            ClearAuthoredNodeSelection();
            ClearHistory();
            unsavedChanges = true;
            InitializeAnchorPathEdit(newPath);
            OnPathChanged?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
        }

        private int BeginPathLoad()
        {
            _ = Interlocked.Increment(ref pathLifetime);
            ClearTransientPathInteractionState();
            return Interlocked.Increment(ref pathLoadGeneration);
        }

        private bool OwnsPathLoad(int loadGeneration) => !stopped && loadGeneration == Volatile.Read(ref pathLoadGeneration);

        public bool Undo()
        {
            if (!CanUndo)
                return false;

            PathModel redoSnapshot = currentPathModel;
            PathModel undoSnapshot = undoHistory.Pop();
            RestoreSnapshot(undoSnapshot);
            if (redoSnapshot != null)
                redoHistory.Push(redoSnapshot);
            unsavedChanges = true;
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        public bool Redo()
        {
            if (!CanRedo)
                return false;

            PathModel undoSnapshot = currentPathModel;
            PathModel redoSnapshot = redoHistory.Pop();
            RestoreSnapshot(redoSnapshot);
            if (undoSnapshot != null)
                undoHistory.Push(undoSnapshot);
            unsavedChanges = true;
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        #region core editing commands
        // Command enablement derived from the current authored path. Each property is cheap and snapshot-driven,
        // so the tool window can poll it to gate its command UI. A null/unconvertible path disables everything.

        /// <summary><see langword="true"/> when the path has nodes but no start node yet.</summary>
        public bool CanAddStart => HasNodeType(snapshot => snapshot.PathNodes.Length > 0 && !HasFlag(snapshot, PathNodeType.Start));

        /// <summary><see langword="true"/> when the path has a start node to remove.</summary>
        public bool CanRemoveStart => HasNodeType(snapshot => HasFlag(snapshot, PathNodeType.Start));

        /// <summary><see langword="true"/> when the path has a start but its last node is not yet an end node.</summary>
        public bool CanAddEnd => HasNodeType(snapshot => snapshot.PathNodes.Length > 0 && HasFlag(snapshot, PathNodeType.Start)
            && (snapshot.PathNodes[^1].NodeType & PathNodeType.End) != PathNodeType.End);

        /// <summary><see langword="true"/> when the path has an end node to remove.</summary>
        public bool CanRemoveEnd => HasNodeType(snapshot => HasFlag(snapshot, PathNodeType.End));

        public bool CanPlaceStartAnchor => !stopped && !IsPlacementActive && !HasPendingRouteCandidateInteraction && TryGetEditablePathModel() != null;

        public bool CanPlaceEndAnchor => !stopped && !IsPlacementActive && !HasPendingRouteCandidateInteraction && TryGetEditablePathModel() is PathModel currentModel && HasFlag(currentModel, PathNodeType.Start);

        /// <summary>
        /// <see langword="true"/> when the idle current path has a start node and can be snapped to track without
        /// changing its View/Edit mode. Passing branches are woven back in where they rejoin the main route;
        /// shapes the generator cannot represent are reported when the snap is attempted.
        /// </summary>
        public bool CanSnapToTrack => HasNodeType(snapshot => snapshot.PathNodes.Length > 0 && HasFlag(snapshot, PathNodeType.Start));

        /// <summary>Whether the current main path, including basic interior waits, can be reversed without changing its chosen track.</summary>
        public bool CanReversePath => !stopped && !repairMode && !IsSaveInProgress && !CanCancelPathInteraction && GetReversePathResult(TryGetEditablePathModel()).Success;

        /// <summary>Cheap composition admission; exact graph and track checks run for the selected source.</summary>
        internal bool CanAppendSavedPath => !stopped && !repairMode && !IsSaveInProgress && !CanCancelPathInteraction
            && currentPathModel?.PathNodes.Length >= 2
            && HasFlag(currentPathModel, PathNodeType.Start) && HasFlag(currentPathModel, PathNodeType.End)
            && currentPathModel.PathNodes.All(node => node != null && node.NextSidingNode == -1 && node.WaitInfo == null
                && (node.NodeType & ~(PathNodeType.Start | PathNodeType.End | PathNodeType.Via | PathNodeType.Junction)) == 0);

        /// <summary>Commits an independently prepared composition only to its unchanged owning editor state.</summary>
        internal PathEditorCommandResult CommitPathCompositionCommand(PathModel source, long revision, PathEditResult composition)
        {
            ArgumentNullException.ThrowIfNull(source);
            ArgumentNullException.ThrowIfNull(composition);
            if (!ReferenceEquals(currentPathModel, source) || CompositionRevision != revision || !CanAppendSavedPath)
                return PathEditorCommandResult.Failed("The current path changed while its extension was loading. Select the saved path again to retry.", PathEditorMessageKind.CompositionSourceChangedWhileLoading, currentPathModel);
            if (!composition.Success)
                return PathEditorCommandResult.FromPathEditResult(composition);

            PushUndoSnapshot(source);
            RestoreSnapshot(composition.PathModel);
            unsavedChanges = true;
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded(composition.Message, composition.MessageKind, currentPathModel);
        }

        /// <summary>Cheap combine admission; the session loads and combines both selected saved paths independently.</summary>
        internal bool CanCombinePaths => !stopped && !repairMode && !IsSaveInProgress && !CanCancelPathInteraction;

        /// <summary>Reserves the existing preview surface without loading a model or changing history, mode or dirty state.</summary>
        internal bool BeginPathCombinationPreview()
        {
            if (!CanCombinePaths)
                return false;

            CancelInteractivePreview();
            IsChoosingPathCombination = true;
            return true;
        }

        internal void PreviewPathCombination(PathModel model)
        {
            ArgumentNullException.ThrowIfNull(model);

            if (!IsChoosingPathCombination)
                throw new InvalidOperationException("No path combination owns the preview.");

            if (!ReferenceEquals(PreviewPathModel, model))
            {
                SetPreviewPath(model);
                editorContext.RequestRedraw();
            }
        }

        internal void ClearPathCombinationPreview()
        {
            if (!IsChoosingPathCombination)
                return;

            IsChoosingPathCombination = false;
            SetPreviewPath(null);
            editorContext.RequestRedraw();
        }

        /// <summary>
        /// Loads an independently prepared combination of two saved paths as a new unsaved path, replacing any
        /// current editor content the same way <see cref="InitializeNewPath"/> does. The combination is unrelated
        /// to the path currently open in the editor, so unlike <see cref="CommitPathCompositionCommand"/> it
        /// never extends that path's own undo history. Opens in view mode without starting interactive editing.
        /// </summary>
        internal PathEditorCommandResult CombinePathsCommand(PathEditResult combination)
        {
            ArgumentNullException.ThrowIfNull(combination);
            if (!CanCombinePaths)
                return PathEditorCommandResult.Failed(combineUnavailableMessage, PathEditorMessageKind.CombineUnavailable, currentPathModel);
            if (!combination.Success)
                return PathEditorCommandResult.FromPathEditResult(combination);

            _ = BeginPathLoad();
            openedImport = null;
            PathModel combined = combination.PathModel with
            {
                Id = NewPathId,
                Name = NewPathId,
                Imported = false,
                Tags = PathSourceBaseline.RemoveReferences(combination.PathModel.Tags),
            };
            path = combined;
            currentPathModel = combined;
            repairMode = false;
            ClearAuthoredNodeSelection();
            ClearHistory();
            unsavedChanges = true;
            RestorePath(combined, false);
            OnPathChanged?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded(combination.Message, combination.MessageKind, currentPathModel);
        }

        /// <summary>        /// Reverses the complete main path after checking both route directions and normal save preflight.
        /// Preserves View/Edit mode, applies one undo step, and never replaces the mutation with a generated route.
        /// Conservatively refuses repeated physical nodes, non-unique used connectors, and zero-length vector spans.
        /// </summary>
        public PathEditorCommandResult ReversePathCommand()
        {
            PathModel source = TryGetEditablePathModel();
            if (stopped || repairMode || IsSaveInProgress || CanCancelPathInteraction)
                return PathEditorCommandResult.Failed(reverseUnavailableMessage, PathEditorMessageKind.ReverseUnavailable, source);

            PathEditResult result = GetReversePathResult(source);
            if (!result.Success)
                return PathEditorCommandResult.FromPathEditResult(result);

            PushUndoSnapshot(source);
            RestoreSnapshot(result.PathModel);
            unsavedChanges = true;
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded(result.Message, result.MessageKind, currentPathModel);
        }

        private PathEditResult GetReversePathResult(PathModel source)
        {
            if (source == null)
                return PathEditResult.Failed(reverseRouteRequiredMessage, PathEditorMessageKind.ReverseRouteRequired, source);
            if (ReferenceEquals(source, reverseSourceModel) && ReferenceEquals(TrackWorld, reverseTrackWorld))
                return reversePathResult;

            reverseSourceModel = source;
            reverseTrackWorld = TrackWorld;
            reversePathResult = PathModelEditor.ReversePath(source);
            if (!reversePathResult.Success)
                return reversePathResult;

            PathModel reversed = reversePathResult.PathModel;
            PathRouteResolution forward = ResolveCurrent(source);
            PathRouteResolution backward = ResolveCurrent(reversed);
            if (!HasExactReverseRoute(source, forward, backward)
                || !TryGetReversalTrackWitness(source, forward, out var forwardWitness)
                || !TryGetReversalTrackWitness(reversed, backward, out var backwardWitness)
                || !forwardWitness.AsEnumerable().Reverse().Select(token => (token.NodeIndex, token.Direction?.Reverse())).SequenceEqual(backwardWitness))
                reversePathResult = PathEditResult.Failed(reverseRouteRequiredMessage, PathEditorMessageKind.ReverseRouteRequired, source);
            else
            {
                PathPersistenceValidationResult savedForward = PathPersistenceValidationPolicy.ValidateForPersistence(source, forward, TrackWorld);
                PathPersistenceValidationResult savedBackward = PathPersistenceValidationPolicy.ValidateForPersistence(reversed, backward, TrackWorld);
                if (!savedForward.PersistenceAllowed || !savedBackward.PersistenceAllowed)
                    reversePathResult = PathEditResult.Failed(reverseSaveRequiredMessage, PathEditorMessageKind.ReverseSaveRequired, source);
                else if (!TryGetReversalTrackWitness(savedForward.PathModel, ResolveCurrent(savedForward.PathModel), out var savedForwardWitness)
                    || !TryGetReversalTrackWitness(savedBackward.PathModel, ResolveCurrent(savedBackward.PathModel), out var savedBackwardWitness)
                    || !forwardWitness.SequenceEqual(savedForwardWitness) || !backwardWitness.SequenceEqual(savedBackwardWitness))
                    reversePathResult = PathEditResult.Failed(reverseRouteRequiredMessage, PathEditorMessageKind.ReverseRouteRequired, source);
            }

            return reversePathResult;
        }

        private static bool HasExactReverseRoute(PathModel source, PathRouteResolution forward, PathRouteResolution backward)
        {
            int count = source.PathNodes.Length;
            if (!HasUnambiguousMainRoute(forward, count) || !HasUnambiguousMainRoute(backward, count)
                || forward.Diagnostics.Any(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.AmbiguousAnchor)
                || backward.Diagnostics.Any(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.AmbiguousAnchor))
                return false;

            int[] reversedIndexes = new int[count];
            int index = forward.MainRoute.StartNodeIndex;
            for (int position = 0; position < count; position++)
            {
                reversedIndexes[index] = count - 1 - position;
                PathRouteAnchor anchor = forward.AuthoredNodeAnchors[index];
                PathRouteAnchor opposite = backward.AuthoredNodeAnchors[count - 1 - position];
                if (anchor.AuthoredNodeIndex != index || opposite.AuthoredNodeIndex != count - 1 - position
                    || !anchor.HasTrackAnchor || !opposite.HasTrackAnchor
                    || anchor.TrackNodeIndex != opposite.TrackNodeIndex
                    || anchor.TrackVectorSectionIndex != opposite.TrackVectorSectionIndex
                    || anchor.Location != opposite.Location
                    || (source.PathNodes[index].NodeIndex > 0 && source.PathNodes[index].NodeIndex != anchor.TrackNodeIndex))
                    return false;
                index = source.PathNodes[index].NextMainNode;
            }

            if (backward.MainRoute.StartNodeIndex != 0 || backward.MainRoute.EndNodeIndex != count - 1)
                return false;
            for (int i = 0; i < forward.MainRoute.Spans.Length; i++)
            {
                ResolvedPathSpan span = forward.MainRoute.Spans[i];
                ResolvedPathSpan opposite = backward.MainRoute.Spans[count - 2 - i];
                if (opposite.FromNodeIndex != reversedIndexes[span.ToNodeIndex]
                    || opposite.ToNodeIndex != reversedIndexes[span.FromNodeIndex]
                    || !span.TrackVectorNodeIndexes.Reverse().SequenceEqual(opposite.TrackVectorNodeIndexes)
                    || !span.Candidates[0].RouteNodeIndexes.Reverse().SequenceEqual(opposite.Candidates[0].RouteNodeIndexes))
                    return false;
            }

            return true;
        }

        private bool TryGetReversalTrackWitness(PathModel model, PathRouteResolution resolution,
            out List<(int NodeIndex, TrackDirection? Direction)> witness)
        {
            witness = new List<(int, TrackDirection?)>();
            if (!HasUnambiguousMainRoute(resolution, model.PathNodes.Length))
                return false;

            foreach (PathRouteAnchor anchor in resolution.AuthoredNodeAnchors)
            {
                if (!anchor.HasTrackAnchor || anchor.AuthoredNodeIndex < 0 || anchor.AuthoredNodeIndex >= model.PathNodes.Length
                    || (model.PathNodes[anchor.AuthoredNodeIndex].NodeIndex > 0
                        && model.PathNodes[anchor.AuthoredNodeIndex].NodeIndex != anchor.TrackNodeIndex))
                    return false;
            }

            // Normal save may inset another departure witness close to an adjacent track. Its geometric
            // warning is not a route choice only when the explicit vector and section binding are retained;
            // the complete directional witness must still match the unambiguous authored route below.
            foreach (PathRouteDiagnostic diagnostic in resolution.Diagnostics.Where(diagnostic => diagnostic.Code == PathRouteDiagnosticCode.AmbiguousAnchor))
            {
                if (diagnostic.NodeIndex < 0 || diagnostic.NodeIndex >= model.PathNodes.Length)
                    return false;
                PathRouteAnchor anchor = resolution.AuthoredNodeAnchors[diagnostic.NodeIndex];
                if (model.PathNodes[diagnostic.NodeIndex].NodeIndex != anchor.TrackNodeIndex
                    || TrackWorld.TrackDatabase.TrackNodes[anchor.TrackNodeIndex] is not VectorNode vector
                    || !double.IsFinite(ReversalAnchorPosition(anchor, vector)))
                    return false;
            }

            TrackDatabase database = TrackWorld.TrackDatabase;
            HashSet<int> visited = new HashSet<int>();
            foreach (ResolvedPathSpan span in resolution.MainRoute.Spans)
            {
                ImmutableArray<int> nodes = span.Candidates[0].RouteNodeIndexes;
                // Node-only witnesses cannot distinguish loop pins. This bounded slice refuses loops and
                // repeated connector occurrences rather than claiming full physical-pin reversal support.
                if (nodes.IsEmpty || nodes.Distinct().Count() != nodes.Length)
                    return false;

                for (int i = 0; i < nodes.Length; i++)
                {
                    int nodeIndex = nodes[i];
                    if (nodeIndex < 0 || nodeIndex >= database.TrackNodes.Length || database.TrackNodes[nodeIndex] == null)
                        return false;
                    int incoming = -1;
                    int outgoing = -1;
                    if ((i > 0 && (!TryGetUniqueReversalConnector(nodes[i - 1], nodeIndex, out _)
                            || !TryGetUniqueReversalConnector(nodeIndex, nodes[i - 1], out incoming)))
                        || (i + 1 < nodes.Length && (!TryGetUniqueReversalConnector(nodeIndex, nodes[i + 1], out outgoing)
                            || !TryGetUniqueReversalConnector(nodes[i + 1], nodeIndex, out _))))
                        return false;

                    TrackDirection? direction = null;
                    if (database.TrackNodes[nodeIndex] is VectorNode vector)
                    {
                        if (nodes.Length == 1)
                        {
                            double from = ReversalAnchorPosition(resolution.AuthoredNodeAnchors[span.FromNodeIndex], vector);
                            double to = ReversalAnchorPosition(resolution.AuthoredNodeAnchors[span.ToNodeIndex], vector);
                            if (!double.IsFinite(from) || !double.IsFinite(to) || Math.Abs(to - from) <= 0.000001)
                                return false;
                            direction = to > from ? TrackDirection.Ahead : TrackDirection.Reverse;
                        }
                        else
                        {
                            if (incoming > 1 || outgoing > 1)
                                return false;
                            direction = outgoing >= 0
                                ? (outgoing == 1 ? TrackDirection.Ahead : TrackDirection.Reverse)
                                : (incoming == 0 ? TrackDirection.Ahead : TrackDirection.Reverse);
                            if (incoming >= 0 && outgoing >= 0 && incoming == outgoing)
                                return false;
                        }
                    }

                    // Materialization splits spans at interior witnesses. Merge their shared boundary only;
                    // retain junctions and reject a later return to any earlier physical node.
                    if (i == 0 && witness.Count > 0 && witness[^1] == (nodeIndex, direction))
                        continue;
                    if (!visited.Add(nodeIndex))
                        return false;
                    witness.Add((nodeIndex, direction));
                }
            }
            return witness.Count > 0;
        }

        private bool TryGetUniqueReversalConnector(int fromNodeIndex, int toNodeIndex, out int connectorIndex)
        {
            connectorIndex = -1;
            ImmutableArray<TrackNodeConnectorIndex> nodes = TrackWorld.TrackDatabase.TrackNodeConnectors;
            if (fromNodeIndex < 0 || fromNodeIndex >= nodes.Length || nodes[fromNodeIndex] == null)
                return false;
            ImmutableArray<TrackNodeConnector> connectors = nodes[fromNodeIndex].TrackNodeConnectors;
            if (connectors.IsDefaultOrEmpty)
                return false;
            for (int i = 0; i < connectors.Length; i++)
            {
                if (connectors[i]?.Link != toNodeIndex)
                    continue;
                if (connectorIndex >= 0)
                    return false;
                connectorIndex = i;
            }
            return connectorIndex >= 0;
        }

        private double ReversalAnchorPosition(PathRouteAnchor anchor, VectorNode vector)
        {
            if (anchor.TrackVectorSectionIndex < 0 || anchor.TrackVectorSectionIndex >= vector.VectorSections.Length)
                return double.NaN;
            double position = 0;
            for (int i = 0; i < anchor.TrackVectorSectionIndex; i++)
                position += TrackWorld.SectionLength(vector.VectorSections[i]);
            return TrackWorld.SectionGeometry.TryGetValue(vector.VectorSections[anchor.TrackVectorSectionIndex], out SectionGeometry geometry)
                ? position + geometry.DistanceOnSection(anchor.Location) : double.NaN;
        }

        private static bool HasUnambiguousMainRoute(PathRouteResolution resolution, int nodeCount)
        {
            return resolution != null && resolution.IsValid && resolution.MainRoute != null
                && resolution.PassingRoutes.IsEmpty && resolution.AuthoredNodeAnchors.Length == nodeCount
                && !resolution.Diagnostics.Any(diagnostic => diagnostic.Code is PathRouteDiagnosticCode.AmbiguousRoute
                    or PathRouteDiagnosticCode.AnchorLocationMismatch)
                && resolution.MainRoute.Spans.Length == nodeCount - 1
                && resolution.MainRoute.Spans.All(span => span.Status == PathRouteSpanStatus.Resolved
                    && span.Candidates.Length == 1 && !span.TrackVectorNodeIndexes.IsEmpty);
        }

        /// <summary>Adds a start node to the current path and records an undo snapshot. Returns the operation result.</summary>
        public PathEditResult AddStart() => ApplyUndoableEdit(PathModelEditor.AddStart);

        /// <summary>Removes the start node from the current path and records an undo snapshot. Returns the operation result.</summary>
        public PathEditResult RemoveStart() => ApplyUndoableEdit(PathModelEditor.RemoveStart);

        /// <summary>Adds an end node to the current path and records an undo snapshot. Returns the operation result.</summary>
        public PathEditResult AddEnd() => ApplyUndoableEdit(PathModelEditor.AddEnd);

        /// <summary>Removes the end node from the current path and records an undo snapshot. Returns the operation result.</summary>
        public PathEditResult RemoveEnd() => ApplyUndoableEdit(PathModelEditor.RemoveEnd);

        /// <summary>Updates editable path metadata as one undoable operation.</summary>
        public PathEditorCommandResult SetMetadataCommand(string name, string start, string end, bool playerPath)
        {
            if (HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.FromPathEditResult(PendingRouteCandidateEditFailure(currentPathModel));
            if (IsPlacementActive)
                return PathEditorCommandResult.Failed("Finish or cancel the active path interaction before editing metadata.", currentPathModel);

            PathModel currentModel = currentPathModel;
            if (currentModel == null)
                return PathEditorCommandResult.Failed("No editable path is currently loaded.", null);

            PathEditResult result = PathModelEditor.SetMetadata(currentModel, name, start, end, playerPath);
            if (!result.Success || ReferenceEquals(result.PathModel, currentModel))
                return PathEditorCommandResult.FromPathEditResult(result);

            PushUndoSnapshot(currentModel);
            RestoreSnapshot(result.PathModel);
            unsavedChanges = true;
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.FromPathEditResult(result);
        }

        public PathEditorCommandResult BeginStartAnchorPlacementCommand()
        {
            return BeginAnchorPlacement(PathEditorPlacementMode.StartAnchor)
                ? PathEditorCommandResult.Succeeded("Select a valid track location for the start anchor.", currentPathModel)
                : PathEditorCommandResult.Failed("Cannot place a start anchor in the current path.", currentPathModel);
        }

        public PathEditorCommandResult BeginEndAnchorPlacementCommand()
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (currentModel == null || !HasFlag(currentModel, PathNodeType.Start))
                return PathEditorCommandResult.Failed("Set a start anchor before placing the end anchor.", currentModel);

            return BeginAnchorPlacement(PathEditorPlacementMode.EndAnchor)
                ? PathEditorCommandResult.Succeeded("Select a valid track location for the end anchor.", currentPathModel)
                : PathEditorCommandResult.Failed("Cannot place an end anchor in the current path.", currentPathModel);
        }

        /// <summary>
        /// Immediately commits an authored start anchor supplied by a map interaction. Unlike placement mode this
        /// does not require a subsequent pointer move or click.
        /// </summary>
        public PathEditorCommandResult SetStartAnchorCommand(PathNode anchor, bool isJunction)
        {
            ArgumentNullException.ThrowIfNull(anchor);

            if (IsPlacementActive)
            {
                if (!IsPlacingStartAnchor || moveSourceModel == null)
                    return PathEditorCommandResult.Failed("Cancel the active placement before setting the start anchor.", currentPathModel);

                PathEditResult placementResult = PathModelEditor.SetStartAnchor(moveSourceModel, anchor, isJunction);
                if (!placementResult.Success)
                    return PathEditorCommandResult.FromPathEditResult(placementResult);

                movePreviewAnchor = anchor;
                movePreviewModel = placementResult.PathModel;
                return PathEditorCommandResult.FromPathEditResult(CommitPlacement());
            }

            PathModel currentModel = TryGetEditablePathModel();
            bool beginRouteBuilding = currentModel != null && !HasFlag(currentModel, PathNodeType.Start);
            PathEditorCommandResult result = ApplyEndpointAnchor(model => PathModelEditor.SetStartAnchor(model, anchor, isJunction));
            if (result.Success && beginRouteBuilding)
                _ = BeginAnchorPlacement(PathEditorPlacementMode.BuildRoute);

            return result;
        }

        /// <summary>Finishes progressive route building at the last committed route point.</summary>
        public PathEditorCommandResult FinishPathCommand()
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.FromPathEditResult(PendingRouteCandidateEditFailure(currentModel));
            if (!CanFinishPath)
                return PathEditorCommandResult.Failed("Add at least one route point before finishing the path.", currentModel);

            ClearMoveNodeState();
            routeAuthoringModel = null;
            path = currentModel;
            currentPathModel = currentModel;
            RestorePath(currentModel, false);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded("Path finished.", currentModel);
        }

        /// <summary>Commits the current route-point preview as the final endpoint and finishes route building.</summary>
        public PathEditorCommandResult FinishPathHereCommand()
        {
            if (HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.FromPathEditResult(PendingRouteCandidateEditFailure(currentPathModel));
            if (!IsBuildingRoute)
                return PathEditorCommandResult.Failed("Route building is not active.", currentPathModel);

            return PathEditorCommandResult.FromPathEditResult(CommitPlacement(false));
        }

        public PathEditorCommandResult AddRoutePointHereCommand(PathNode anchor, bool isJunction, bool finishPath)
        {
            ArgumentNullException.ThrowIfNull(anchor);

            if (HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.FromPathEditResult(PendingRouteCandidateEditFailure(currentPathModel));
            if (!IsBuildingRoute || moveSourceModel == null)
                return PathEditorCommandResult.Failed("Route building is not active.", currentPathModel);

            PathEditResult routePoint = AddRoutePoint(moveSourceModel, anchor, isJunction);
            if (!routePoint.Success)
                return PathEditorCommandResult.FromPathEditResult(routePoint);

            movePreviewAnchor = anchor;
            movePreviewAuthoringModel = routePoint.PathModel;
            movePreviewSpanCommit = EvaluateSpanCommit(routePoint.PathModel, routePoint.ChangedNodeIndexes,
                "Route point added.", moveSourceModel, true);
            if (movePreviewSpanCommit.Status == PathSpanCommitStatus.Unresolved)
                return PathEditorCommandResult.Failed(movePreviewSpanCommit.Message, currentPathModel);

            movePreviewModel = movePreviewSpanCommit.PathModel;
            return PathEditorCommandResult.FromPathEditResult(CommitPlacement(!finishPath));
        }

        /// <summary>
        /// Immediately commits an authored end anchor supplied by a map interaction. Unlike placement mode this
        /// does not require a subsequent pointer move or click.
        /// </summary>
        public PathEditorCommandResult SetEndAnchorCommand(PathNode anchor, bool isJunction)
        {
            if (IsPlacementActive)
                return PathEditorCommandResult.Failed("Cancel the active placement before setting the end anchor.", currentPathModel);

            return ApplyEndpointAnchor(model => PathModelEditor.SetEndAnchor(model, anchor, isJunction));
        }

        private PathEditorCommandResult ApplyEndpointAnchor(Func<PathModel, PathEditResult> edit)
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (stopped || currentModel == null)
                return PathEditorCommandResult.Failed("No editable path is currently loaded.", currentModel);
            if (HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.Failed("Accept or cancel the pending route candidate before editing the path.", currentModel);

            PathSpanCommitResult spanCommit = ResolveAnchorSpan(currentModel, edit, true);
            switch (spanCommit.Status)
            {
                case PathSpanCommitStatus.Resolved:
                    PathEditResult committed = ApplyUndoableEdit(_ => PathEditResult.Succeeded(spanCommit.Message, spanCommit.PathModel, spanCommit.ChangedNodeIndexes));
                    return PathEditorCommandResult.FromPathEditResult(committed);
                case PathSpanCommitStatus.Ambiguous:
                    BeginPendingAmbiguousSpanCommit(currentModel, spanCommit);
                    return PathEditorCommandResult.Failed(spanCommit.Message, currentModel);
                default:
                    return PathEditorCommandResult.Failed(spanCommit.Message, currentModel);
            }
        }

        #region unified span commit
        // Single span-resolve-then-commit routine shared by every authored anchor mutation (start, end, move,
        // via). The authored edit is applied to a tentative model only; the affected spans (those bounded by an
        // edited node) are resolved and, when unambiguous, materialized into concrete nodes. Nothing is committed
        // and no history is touched here: the caller commits the returned model exactly once.
        private PathSpanCommitResult ResolveAnchorSpan(PathModel sourceModel, Func<PathModel, PathEditResult> anchorEdit)
            => ResolveAnchorSpan(sourceModel, anchorEdit, false);

        private PathSpanCommitResult ResolveAnchorSpan(PathModel sourceModel, Func<PathModel, PathEditResult> anchorEdit, bool allowAutomaticReversal)
        {
            ArgumentNullException.ThrowIfNull(sourceModel);
            ArgumentNullException.ThrowIfNull(anchorEdit);

            if (stopped || CanCancelPathInteraction)
                return PathSpanCommitResult.Failed(CatalogManager.Catalog.GetString("Finish or cancel the active path interaction before editing the path."), sourceModel);

            PathEditResult edit = anchorEdit(sourceModel);
            return edit.Success
                ? EvaluateSpanCommit(edit.PathModel, edit.ChangedNodeIndexes, edit.Message, sourceModel, allowAutomaticReversal)
                : PathSpanCommitResult.Failed(edit.Message, sourceModel);
        }

        // Resolves tentativeModel, inspects only the spans adjacent to changedNodeIndexes, and materializes the
        // generated intermediaries when every affected span resolved to a single route.
        private PathSpanCommitResult EvaluateSpanCommit(PathModel tentativeModel, ImmutableArray<int> changedNodeIndexes, string message, PathModel sourceModel)
            => EvaluateSpanCommit(tentativeModel, changedNodeIndexes, message, sourceModel, false);

        private PathSpanCommitResult EvaluateSpanCommit(PathModel tentativeModel, ImmutableArray<int> changedNodeIndexes, string message, PathModel sourceModel, bool allowAutomaticReversal)
            => EvaluateSpanCommit(tentativeModel, changedNodeIndexes, message, sourceModel, allowAutomaticReversal, CancellationToken.None);

        // allowAutomaticReversal is set by the endpoint-authoring commands (route building, Set End Here). When the
        // requested target only fails because it lies behind the current direction of travel, retry once with the
        // preceding route point marked as a reversal, which is what the user means by clicking back along the path.
        private PathSpanCommitResult EvaluateSpanCommit(PathModel tentativeModel, ImmutableArray<int> changedNodeIndexes, string message,
            PathModel sourceModel, bool allowAutomaticReversal, CancellationToken cancellationToken)
        {
            PathRouteResolution resolution = PathRouteResolver.Resolve(tentativeModel, TrackWorld, PathRouteResolverOptions.Default, cancellationToken);
            if (PathPersistenceValidationPolicy.TryGetPreservationFailure(tentativeModel, resolution,
                out PathPersistenceValidationResult preservationFailure))
            {
                return PathSpanCommitResult.Unresolved(preservationFailure.FailureMessage, sourceModel);
            }

            ImmutableArray<ResolvedPathSpan> affectedSpans = AffectedSpans(resolution, changedNodeIndexes);

            if (affectedSpans.IsEmpty)
            {
                return CanCommitStandaloneStartAnchor(tentativeModel, changedNodeIndexes)
                    ? PathSpanCommitResult.Resolved(message, tentativeModel, changedNodeIndexes)
                    : PathSpanCommitResult.Unresolved("The edit did not produce a route span that can be materialized.", sourceModel);
            }

            ImmutableArray<ResolvedPathSpan> ambiguousSpans = affectedSpans
                .Where(span => span.Status == PathRouteSpanStatus.Ambiguous || span.Candidates.Length > 1)
                .ToImmutableArray();
            if (!ambiguousSpans.IsEmpty)
            {
                return PathSpanCommitResult.Ambiguous(
                    $"The affected span has {ambiguousSpans[0].Candidates.Length} equal-cost routes; choose a candidate or add a via point.",
                    tentativeModel, ambiguousSpans, changedNodeIndexes);
            }

            if (affectedSpans.Any(span => span.Status is PathRouteSpanStatus.Unresolved or PathRouteSpanStatus.NotResolved))
            {
                return TryReverseAndResolve(tentativeModel, changedNodeIndexes, message, sourceModel, allowAutomaticReversal, cancellationToken)
                    ?? PathSpanCommitResult.Unresolved(
                        "The affected span could not be routed; click closer to the last anchor or add a via point.",
                        sourceModel);
            }

            if (HasImplicitRouteBack(tentativeModel, resolution.MainRoute?.Spans ?? ImmutableArray<ResolvedPathSpan>.Empty, affectedSpans))
            {
                return TryReverseAndResolve(tentativeModel, changedNodeIndexes, message, sourceModel, allowAutomaticReversal, cancellationToken)
                    ?? PathSpanCommitResult.Unresolved(
                        "The affected span reverses over the existing route; mark the route point as a reversal before routing back.",
                        sourceModel);
            }

            // Materialize the generated intermediaries so the committed model is the single persistence source.
            PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.MaterializeResolvedPath(tentativeModel, resolution, TrackWorld);
            if (!materialization.PersistenceAllowed)
                return PathSpanCommitResult.Unresolved(materialization.FailureMessage, sourceModel);

            PathRouteDiagnostic eventDiagnostic = FindNewSimulatorEventDiagnostic(sourceModel, tentativeModel, materialization, changedNodeIndexes);
            return eventDiagnostic == null
                ? PathSpanCommitResult.Resolved(message, materialization.PathModel, materialization.ChangedNodeIndexes)
                : PathSpanCommitResult.Unresolved(PathPersistenceValidationPolicy.DiagnosticMessage(eventDiagnostic), sourceModel);
        }

        // Marks the route point preceding the end anchor as a reversal and re-evaluates. Preserve the actual
        // refusal (including event repair guidance); inapplicable or ambiguous retries keep the original failure.
        private PathSpanCommitResult TryReverseAndResolve(PathModel tentativeModel, ImmutableArray<int> changedNodeIndexes, string message, PathModel sourceModel, bool allowAutomaticReversal, CancellationToken cancellationToken)
        {
            if (!allowAutomaticReversal)
                return null;

            int reversalNodeIndex = PrecedingEndNodeIndex(tentativeModel);
            if (reversalNodeIndex < 0)
                return null;

            PathEditResult reversal = PathModelEditor.SetReversalPoint(tentativeModel, reversalNodeIndex);
            if (!reversal.Success)
                return null;

            ImmutableArray<int> reversalChangedNodes = changedNodeIndexes.Contains(reversalNodeIndex)
                ? changedNodeIndexes
                : changedNodeIndexes.Add(reversalNodeIndex);
            PathSpanCommitResult result = EvaluateSpanCommit(reversal.PathModel, reversalChangedNodes,
                $"{message} Reversal added at node {reversalNodeIndex}.", sourceModel, false, cancellationToken);

            return result.Status == PathSpanCommitStatus.Ambiguous ? null : result;
        }

        private static bool CanCommitStandaloneStartAnchor(PathModel pathModel, ImmutableArray<int> changedNodeIndexes)
        {
            ImmutableArray<PathNode> nodes = pathModel.PathNodes.IsDefault ? ImmutableArray<PathNode>.Empty : pathModel.PathNodes;
            return nodes.Length == 1
                && changedNodeIndexes.Length == 1
                && changedNodeIndexes[0] == 0
                && nodes[0].NodeType.Includes(PathNodeType.Start)
                && nodes[0].NextMainNode == -1
                && nodes[0].NextSidingNode == -1;
        }

        // The node linking to the end anchor on the main chain, i.e. the route point committed just before it.
        private static int PrecedingEndNodeIndex(PathModel pathModel)
        {
            ImmutableArray<PathNode> nodes = pathModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            int endIndex = -1;

            for (int i = 0; i < nodes.Length; i++)
            {
                if (nodes[i].NodeType.Includes(PathNodeType.End))
                {
                    endIndex = i;
                    break;
                }
            }

            if (endIndex < 0)
                return -1;

            for (int i = 0; i < nodes.Length; i++)
            {
                if (nodes[i].NextMainNode == endIndex)
                    return i;
            }

            return -1;
        }

        internal static bool HasImplicitRouteBack(PathModel pathModel, ImmutableArray<ResolvedPathSpan> allSpans, ImmutableArray<ResolvedPathSpan> affectedSpans)
        {
            if (pathModel == null || allSpans.IsDefaultOrEmpty || affectedSpans.IsDefaultOrEmpty)
                return false;

            HashSet<(int From, int To)> precedingEdges = new HashSet<(int From, int To)>();
            foreach (ResolvedPathSpan span in allSpans)
            {
                if (affectedSpans.Contains(span) && !(span.FromNodeIndex >= 0 && span.FromNodeIndex < pathModel.PathNodes.Length &&
                    pathModel.PathNodes[span.FromNodeIndex].NodeType.Includes(PathNodeType.Reversal)))
                {
                    ImmutableArray<int> route = PrimaryRoute(span);
                    for (int i = 1; i < route.Length; i++)
                    {
                        if (precedingEdges.Contains((route[i], route[i - 1])))
                            return true;
                    }
                }

                AddRouteEdges(precedingEdges, span);
            }

            return false;
        }

        private static void AddRouteEdges(HashSet<(int From, int To)> edges, ResolvedPathSpan span)
        {
            ImmutableArray<int> route = PrimaryRoute(span);
            for (int i = 1; i < route.Length; i++)
                edges.Add((route[i - 1], route[i]));
        }

        private static ImmutableArray<int> PrimaryRoute(ResolvedPathSpan span)
        {
            return span.Candidates.IsDefaultOrEmpty
                ? span.TrackVectorNodeIndexes
                : span.Candidates[0].RouteNodeIndexes;
        }

        // Adjacency-based span boundaries: a span is affected when one of its bounding nodes was edited. Without
        // any changed node (or resolved span) the whole route is considered affected.
        private static ImmutableArray<ResolvedPathSpan> AffectedSpans(PathRouteResolution resolution, ImmutableArray<int> changedNodeIndexes)
        {
            ImmutableArray<ResolvedPathSpan> spans = resolution?.MainRoute?.Spans ?? ImmutableArray<ResolvedPathSpan>.Empty;
            if (spans.IsDefaultOrEmpty)
                return ImmutableArray<ResolvedPathSpan>.Empty;
            if (changedNodeIndexes.IsDefaultOrEmpty)
                return spans;

            return spans
                .Where(span => changedNodeIndexes.Contains(span.FromNodeIndex) || changedNodeIndexes.Contains(span.ToNodeIndex))
                .ToImmutableArray();
        }

        private void BeginPendingAmbiguousSpanCommit(PathModel sourceModel, PathSpanCommitResult spanCommit,
            bool resumeRouteBuilding = false)
        {
            pendingAmbiguousSpanCommit = new PendingAmbiguousSpanCommit(sourceModel, TryGetEditablePathModel(), spanCommit.PathModel,
                spanCommit.ChangedNodeIndexes, spanCommit.AmbiguousSpans, resumeRouteBuilding);
            SetPendingCandidatePreview();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
        }

        private void SetPendingCandidatePreview()
        {
            if (pendingAmbiguousSpanCommit == null)
                return;

            PathModel previewModel = BuildPendingCandidateModel(false, out string failure)?.PathModel;
            if (previewModel == null)
            {
                SetPreviewPath(pendingAmbiguousSpanCommit.TentativeModel);
                LogPendingRouteCandidatePreviewFailed(Logger, failure);
            }
            else
            {
                SetPreviewPath(previewModel);
            }
        }

        private PathPersistenceValidationResult BuildPendingCandidateModel(bool requireExplicitSelections, out string failure)
        {
            failure = null;
            Dictionary<int, ResolvedRouteCandidate> selectedCandidates = new Dictionary<int, ResolvedRouteCandidate>();
            foreach (ResolvedPathSpan span in pendingAmbiguousSpanCommit.AmbiguousSpans.OrderByDescending(span => span.FromNodeIndex))
            {
                if (!pendingAmbiguousSpanCommit.CandidateSelections.TryGetValue(span.FromNodeIndex, out int candidateIndex))
                {
                    if (requireExplicitSelections)
                    {
                        failure = $"Select a route candidate for the span starting at node {span.FromNodeIndex}.";
                        return null;
                    }

                    continue;
                }

                if (candidateIndex < 0 || candidateIndex >= span.Candidates.Length)
                {
                    failure = $"No route candidate {candidateIndex} exists for the span starting at node {span.FromNodeIndex}.";
                    return null;
                }

                selectedCandidates.Add(span.FromNodeIndex, span.Candidates[candidateIndex]);
            }

            PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.MaterializeSelectedRoutes(
                pendingAmbiguousSpanCommit.TentativeModel, TrackWorld, selectedCandidates);
            if (!materialization.PersistenceAllowed)
            {
                failure = materialization.FailureMessage;
                return null;
            }

            return materialization;
        }

        public PathEditResult PreviewPendingRouteCandidate(int fromNodeIndex, int candidateIndex)
        {
            if (pendingAmbiguousSpanCommit == null)
                return PathEditResult.Failed("No pending ambiguous route selection exists.", TryGetEditablePathModel());

            if (!ReferenceEquals(TryGetEditablePathModel(), pendingAmbiguousSpanCommit.OwnershipModel))
                return DiscardStalePendingRouteCandidate();

            ResolvedPathSpan span = pendingAmbiguousSpanCommit.AmbiguousSpans.FirstOrDefault(item => item.FromNodeIndex == fromNodeIndex);
            if (span == null || candidateIndex < 0 || candidateIndex >= span.Candidates.Length)
                return PathEditResult.Failed($"No route candidate {candidateIndex} exists for the span starting at node {fromNodeIndex}.", pendingAmbiguousSpanCommit.SourceModel);

            pendingAmbiguousSpanCommit.CandidateSelections[fromNodeIndex] = candidateIndex;
            PathModel previewModel = BuildPendingCandidateModel(false, out string failure)?.PathModel;
            if (previewModel == null)
            {
                pendingAmbiguousSpanCommit.CandidateSelections.Remove(fromNodeIndex);
                return PathEditResult.Failed(failure, pendingAmbiguousSpanCommit.SourceModel);
            }

            SetPreviewPath(previewModel);
            SetPreviewedRouteCandidate(fromNodeIndex, candidateIndex);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditResult.Succeeded($"Previewing route candidate {candidateIndex} for the span starting at node {fromNodeIndex}.",
                pendingAmbiguousSpanCommit.SourceModel, ImmutableArray<int>.Empty);
        }

        public PathEditResult AcceptPendingRouteCandidate(int fromNodeIndex, int candidateIndex)
        {
            PathEditResult preview = PreviewPendingRouteCandidate(fromNodeIndex, candidateIndex);
            if (!preview.Success)
                return preview;
            if (!ReferenceEquals(TryGetEditablePathModel(), pendingAmbiguousSpanCommit?.OwnershipModel))
                return DiscardStalePendingRouteCandidate();

            PathPersistenceValidationResult materialization = BuildPendingCandidateModel(true, out string failure);
            if (materialization == null)
                return PathEditResult.Failed(failure, pendingAmbiguousSpanCommit.SourceModel);

            PathModel sourceModel = pendingAmbiguousSpanCommit.SourceModel;
            PathRouteDiagnostic eventDiagnostic = FindNewSimulatorEventDiagnostic(sourceModel, pendingAmbiguousSpanCommit.TentativeModel, materialization, pendingAmbiguousSpanCommit.ChangedNodeIndexes);
            if (eventDiagnostic != null)
                return PathEditResult.Failed(PathPersistenceValidationPolicy.DiagnosticMessage(eventDiagnostic), sourceModel);

            PathModel materialized = materialization.PathModel;
            ImmutableArray<int> changedNodeIndexes = pendingAmbiguousSpanCommit.ChangedNodeIndexes;
            bool resumeRouteBuilding = pendingAmbiguousSpanCommit.ResumeRouteBuilding;
            pendingAmbiguousSpanCommit = null;
            ClearPreviewedRouteCandidate();
            ClearMoveNodeState();
            PushUndoSnapshot(sourceModel);
            unsavedChanges = true;
            path = materialized;
            currentPathModel = materialized;
            RestorePath(materialized, EditMode);
            SelectPathItem(changedNodeIndexes.IsDefaultOrEmpty ? -1 : changedNodeIndexes[0]);
            if (resumeRouteBuilding)
                _ = BeginAnchorPlacement(PathEditorPlacementMode.BuildRoute);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditResult.Succeeded("Route candidate accepted.", materialized, changedNodeIndexes);
        }

        public void CancelPendingRouteCandidate()
        {
            if (pendingAmbiguousSpanCommit == null)
                return;
            if (!ReferenceEquals(TryGetEditablePathModel(), pendingAmbiguousSpanCommit.OwnershipModel))
            {
                _ = DiscardStalePendingRouteCandidate();
                return;
            }
            if (IsPlacementActive && pendingViaSourceModel != null)
            {
                _ = CancelPlacement();
                return;
            }

            pendingAmbiguousSpanCommit = null;
            ClearMovePreview();
            movePreviewAuthoringModel = null;
            ClearPreviewedRouteCandidate();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
        }

        private PathEditResult DiscardStalePendingRouteCandidate()
        {
            pendingAmbiguousSpanCommit = null;
            ClearMoveNodeState();
            routeAuthoringModel = null;
            ClearPreviewedRouteCandidate();
            PathModel currentModel = TryGetEditablePathModel();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditResult.Failed(CatalogManager.Catalog.GetString("The path changed while the route candidate was pending; the candidate was canceled."), currentModel);
        }
        #endregion

        private bool BeginAnchorPlacement(PathEditorPlacementMode mode)
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (stopped || currentModel == null || IsPlacementActive || HasPendingRouteCandidateInteraction)
                return false;

            placementSourceEditMode = EditMode;
            placementSourceUnsavedChanges = unsavedChanges;
            if (!EditMode && !repairMode)
            {
                path = currentModel;
                currentPathModel = currentModel;
                RestorePath(currentModel, false);
            }

            placementMode = mode;
            if (mode == PathEditorPlacementMode.BuildRoute)
                routeAuthoringModel ??= currentModel;
            moveSourceModel = mode == PathEditorPlacementMode.BuildRoute ? routeAuthoringModel : currentModel;
            movePreviewModel = null;
            movePreviewAuthoringModel = null;
            movePreviewAnchor = null;
            movingNodeIndex = mode == PathEditorPlacementMode.StartAnchor
                ? IndexOfNodeType(currentModel, PathNodeType.Start, 0)
                : IndexOfNodeType(currentModel, PathNodeType.End, currentModel.PathNodes.Length);
            UseStandaloneActivePathPointPreview = true;
            ActivatePathPlacementInput();
            if (mode == PathEditorPlacementMode.BuildRoute && movingNodeIndex < currentModel.PathNodes.Length)
                _ = InitializeActivePathPointPreview(movingNodeIndex);
            SelectPathItem(movingNodeIndex < currentModel.PathNodes.Length ? movingNodeIndex : -1);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        /// <summary>
        /// Truncates the path after the node at <paramref name="nodeIndex"/>, marking it as the new end, and
        /// records an undo snapshot. Returns the operation result.
        /// </summary>
        public PathEditResult RemoveRestOfPath(int nodeIndex)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => EvaluateRestOfPathRemoval(model, nodeIndex), true);
        }

        public PathEditorCommandResult RemoveRestOfPathCommand(int nodeIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(RemoveRestOfPath(nodeIndex));
        }

        /// <summary>
        /// Re-resolves the whole path against the current track: every node is re-anchored through its hybrid
        /// anchor (stored track node index first, stored location when that index no longer matches the layout),
        /// and the route is rebuilt along the resolved anchors, weaving any resolved passing branches back into
        /// the generated graph. This is the whole-path counterpart to <see cref="RepairSelectedNode"/>: where
        /// that repairs a single node, this performs the legacy "fix broken path" operation for the entire path.
        /// On an unchanged layout it is near-idempotent (no node churn). Records an undo snapshot. Refuses paths
        /// the resolver cannot resolve or whose passing shapes the generator cannot represent; the reason is
        /// returned in the result.
        /// </summary>
        public PathEditResult SnapToTrack()
        {
            return IsSaveInProgress
                ? PathEditResult.Failed(CatalogManager.Catalog.GetString("Wait for the current save to finish before re-resolving the path."), TryGetEditablePathModel())
                : ApplyUndoableEdit(model => SnapPathToTrack(model, TrackWorld));
        }

        public PathEditorCommandResult ReResolvePathCommand()
        {
            return PathEditorCommandResult.FromPathEditResult(SnapToTrack());
        }

        public bool TryGetPathSpanAt(in PointD location, double toleranceWorldUnits, out int fromNodeIndex, out PathNode placementAnchor)
        {
            return TryGetRenderedMainPathSpanAt(location, toleranceWorldUnits, out fromNodeIndex, out placementAnchor);
        }

        /// <summary>
        /// Returns the equal-cost route candidates for the span starting at <paramref name="fromNodeIndex"/>, or
        /// an empty array when the span is unambiguous.
        /// </summary>
        public ImmutableArray<ResolvedRouteCandidate> GetSpanCandidates(int fromNodeIndex)
        {
            foreach (ResolvedPathSpan span in GetAmbiguousSpans())
            {
                if (span.FromNodeIndex == fromNodeIndex)
                    return span.Candidates;
            }

            return ImmutableArray<ResolvedRouteCandidate>.Empty;
        }

        /// <summary>
        /// Whether the current path can be appended to interactively.
        /// </summary>
        public bool CanContinuePath => !stopped && TrainPath != null && !EditMode && !repairMode && !IsSaveInProgress && !IsMovingNode && !CanCancelPathInteraction
            && TryGetEditablePathModel() is PathModel currentModel && HasFlag(currentModel, PathNodeType.End);

        /// <summary>
        /// Starts resolver-backed interactive appending on the current path. Each click commits one resolved span
        /// and keeps Build Route active for the next route point.
        /// </summary>
        public PathEditorCommandResult ContinuePathCommand()
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (currentModel == null)
                return PathEditorCommandResult.Failed("No editable path is currently loaded.", null);

            if (stopped || IsSaveInProgress || repairMode)
                return PathEditorCommandResult.Failed("Cannot continue the current path.", currentModel);

            if (!HasFlag(currentModel, PathNodeType.End))
                return PathEditorCommandResult.Failed("Set an end anchor before extending the path.", currentModel);

            if (EditMode)
            {
                path = currentModel;
                currentPathModel = currentModel;
                RestorePath(currentModel, false);
            }

            return BeginAnchorPlacement(PathEditorPlacementMode.BuildRoute)
                ? PathEditorCommandResult.Succeeded("Click a track location to add the next route point.", currentPathModel)
                : PathEditorCommandResult.Failed("Cannot continue the current path.", currentPathModel);
        }

        public bool CanMoveNode(int nodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            ImmutableArray<PathNode> nodes = currentModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            if (stopped || IsSaveInProgress || CanCancelPathInteraction || nodeIndex < 0 || nodeIndex >= nodes.Length)
                return false;

            return !nodes.Any(node => node.NextSidingNode >= 0)
                || PathModelEditor.TryGetPassingBranchNodeRole(currentModel, nodeIndex, out PassingBranchNodeRole role, out _)
                    && role is PassingBranchNodeRole.BranchInterior or PassingBranchNodeRole.MainRoute;
        }

        /// <summary>
        /// Finds the path node closest to <paramref name="location"/> within <paramref name="toleranceWorldUnits"/>.
        /// Used for map surface hit testing; returns false when no node is within tolerance.
        /// </summary>
        public bool TryGetPathNodeAt(in PointD location, double toleranceWorldUnits, out int nodeIndex)
            => TryGetPathNodeAt(TrainPath?.PathPoints, location, toleranceWorldUnits, out nodeIndex);

        /// <summary>
        /// Finds the path point closest to <paramref name="location"/> within <paramref name="toleranceWorldUnits"/>.
        /// </summary>
        internal static bool TryGetPathNodeAt(IReadOnlyList<TrainPathPointBase> pathPoints, in PointD location, double toleranceWorldUnits, out int nodeIndex)
        {
            nodeIndex = -1;
            if (toleranceWorldUnits <= 0)
                return false;

            if (pathPoints == null || pathPoints.Count == 0)
                return false;

            double closestDistanceSquared = toleranceWorldUnits * toleranceWorldUnits;
            for (int i = 0; i < pathPoints.Count; i++)
            {
                double distanceSquared = pathPoints[i].Location.DistanceSquared(location);
                if (distanceSquared <= closestDistanceSquared)
                {
                    closestDistanceSquared = distanceSquared;
                    nodeIndex = i;
                }
            }

            return nodeIndex >= 0;
        }

        public PathEditResult RepairSelectedNode(int nodeIndex)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => PathModelEditor.RepairNode(model, nodeIndex, TrackWorld));
        }

        public bool CanRepairNode(int nodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            return currentModel != null && PathModelEditor.RepairNode(currentModel, nodeIndex, TrackWorld).Success;
        }

        public bool CanRemoveViaPoint(int nodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            return currentModel != null && !HasPendingRouteCandidateInteraction && EvaluateViaPointRemoval(currentModel, nodeIndex).Success;
        }

        public bool CanClearWaitPoint(int nodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            return currentModel != null && PathModelEditor.ClearWaitPoint(currentModel, nodeIndex).Success;
        }

        /// <summary>Whether a positive wait can be set without introducing a known Simulator event incompatibility.</summary>
        public bool CanSetWaitPoint(int nodeIndex) => CanSetEvent(nodeIndex, false);

        public bool CanSetReversalPoint(int nodeIndex)
        {
            return CanSetEvent(nodeIndex, true);
        }

        public bool CanClearReversalPoint(int nodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            return currentModel != null && PathModelEditor.ClearReversalPoint(currentModel, nodeIndex).Success;
        }

        public bool CanRemoveRestOfPath(int nodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            return currentModel != null && !HasPendingRouteCandidateInteraction && EvaluateRestOfPathRemoval(currentModel, nodeIndex).Success;
        }

        private PathEditResult EvaluateRestOfPathRemoval(PathModel sourceModel, int nodeIndex)
        {
            PathEditResult edit = PathModelEditor.RemoveRestOfPath(sourceModel, nodeIndex);
            if (!edit.Success || !edit.PathModel.PathNodes.Any(node => node.NextSidingNode >= 0))
                return edit;

            PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ResolveAndMaterialize(edit.PathModel, TrackWorld);
            if (!validation.PersistenceAllowed)
                return PathEditResult.Failed(validation.FailureMessage, sourceModel);

            PathPersistenceValidationResult verification = PathPersistenceValidationPolicy.ResolveAndMaterialize(validation.PathModel, TrackWorld);
            if (!verification.PersistenceAllowed)
                return PathEditResult.Failed(verification.FailureMessage, sourceModel);

            int updatedEndIndex = IndexOfNodeType(verification.PathModel, PathNodeType.End, -1);
            return PathEditResult.Succeeded(edit.Message, verification.PathModel, ImmutableArray.Create(updatedEndIndex));
        }

        public void SelectAuthoredNode(int nodeIndex)
        {
            ImmutableArray<PathNode> nodes = currentPathModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            if (nodeIndex < 0 || nodeIndex >= nodes.Length)
            {
                ClearAuthoredNodeSelection();
                if (!repairMode)
                    ClearPathHighlight();
                return;
            }

            selectedAuthoredNodeIndex = nodeIndex;
            selectedAuthoredNode = nodes[nodeIndex];
            if (!repairMode)
                SelectPathItem(nodeIndex);
        }

        public void HighlightDiagnosticTarget(int nodeIndex, int fromNodeIndex, int toNodeIndex)
        {
            if (nodeIndex >= 0)
            {
                SelectAuthoredNode(nodeIndex);
                return;
            }

            if (fromNodeIndex >= 0 && toNodeIndex >= 0 && HighlightPathSpan(fromNodeIndex, toNodeIndex))
                return;

            if (fromNodeIndex >= 0)
            {
                SelectAuthoredNode(fromNodeIndex);
                return;
            }

            SelectAuthoredNode(-1);
        }

        /// <summary>
        /// Marks the node at <paramref name="nodeIndex"/> as a wait point with the given wait time in seconds and
        /// records an undo snapshot. Returns the operation result.
        /// </summary>
        public PathEditResult SetWaitPoint(int nodeIndex, int waitTimeSeconds)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => EvaluateEventEdit(model, PathModelEditor.SetWaitPoint(model, nodeIndex, waitTimeSeconds)));
        }

        public PathEditResult SetWaitOperation(int nodeIndex, PathNodeWaitInfo operation)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => EvaluateEventEdit(model, PathModelEditor.SetWaitOperation(model, nodeIndex, operation)));
        }

        /// <summary>Clears the wait point on the node at <paramref name="nodeIndex"/> and records an undo snapshot.</summary>
        public PathEditResult ClearWaitPoint(int nodeIndex)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => PathModelEditor.ClearWaitPoint(model, nodeIndex));
        }

        /// <summary>Marks the node at <paramref name="nodeIndex"/> as a reversal point and records an undo snapshot.</summary>
        public PathEditResult SetReversalPoint(int nodeIndex)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => EvaluateEventEdit(model, PathModelEditor.SetReversalPoint(model, nodeIndex)));
        }

        /// <summary>Clears the reversal point on the node at <paramref name="nodeIndex"/> and records an undo snapshot.</summary>
        public PathEditResult ClearReversalPoint(int nodeIndex)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => PathModelEditor.ClearReversalPoint(model, nodeIndex));
        }

        /// <summary>
        /// Returns cached authored-target event diagnostics. Unmaterializable drafts expose only bounded node
        /// checks; continuous-vector reversal state is checked only when the generated junctions are known.
        /// </summary>
        public ImmutableArray<PathRouteDiagnostic> GetSimulatorEventDiagnostics()
        {
            PathModel model = TryGetEditablePathModel();
            if (model == null)
                return ImmutableArray<PathRouteDiagnostic>.Empty;
            if (ReferenceEquals(simulatorEventDiagnosticsModel, model))
                return simulatorEventDiagnostics;

            PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.ResolveAndMaterialize(model, ResolveCurrent(model), TrackWorld);
            simulatorEventDiagnostics = materialization.PersistenceAllowed
                ? PathPersistenceValidationPolicy.GetSimulatorEventDiagnostics(model, materialization, TrackWorld)
                : GetAuthoredSimulatorEventDiagnostics(model);
            simulatorEventDiagnosticsModel = model;
            return simulatorEventDiagnostics;
        }

        private static ImmutableArray<PathRouteDiagnostic> GetAuthoredSimulatorEventDiagnostics(PathModel model)
        {
            ImmutableArray<PathRouteDiagnostic>.Builder diagnostics = ImmutableArray.CreateBuilder<PathRouteDiagnostic>();
            ImmutableArray<PathNode> nodes = model.PathNodes.IsDefault ? ImmutableArray<PathNode>.Empty : model.PathNodes;
            bool hasPassingBranch = nodes.Any(node => node?.NextSidingNode >= 0) && nodes.All(node => node != null);
            bool foundStart = false;
            for (int i = 0; i < nodes.Length; i++)
            {
                PathNode node = nodes[i];
                if (node == null)
                    continue;

                bool isFirst = !foundStart && node.NodeType.Includes(PathNodeType.Start);
                foundStart |= isFirst;
                bool isPassingInterior = hasPassingBranch
                    && PathModelEditor.TryGetPassingBranchNodeRole(model, i, out PassingBranchNodeRole role, out _)
                    && role == PassingBranchNodeRole.BranchInterior;
                PathRouteDiagnostic diagnostic = PathSimulatorEventCompatibility.ValidateNode(node, i, isFirst, isPassingInterior);
                if (diagnostic != null)
                    diagnostics.Add(diagnostic);
            }

            return diagnostics.ToImmutable();
        }

        private bool CanSetEvent(int nodeIndex, bool reversal)
        {
            PathModel model = TryGetEditablePathModel();
            if (model == null || stopped || HasPendingRouteCandidateInteraction)
                return false;
            if (!ReferenceEquals(simulatorEventCapabilityModel, model))
            {
                simulatorEventCapabilities.Clear();
                simulatorEventCapabilityModel = model;
            }

            if (!simulatorEventCapabilities.TryGetValue((nodeIndex, reversal), out bool allowed))
            {
                PathEditResult edit = reversal ? PathModelEditor.SetReversalPoint(model, nodeIndex)
                    : PathModelEditor.SetWaitPoint(model, nodeIndex, 1);
                allowed = EvaluateEventEdit(model, edit).Success;
                simulatorEventCapabilities.Add((nodeIndex, reversal), allowed);
            }

            return allowed;
        }

        private PathEditResult EvaluateEventEdit(PathModel sourceModel, PathEditResult edit)
        {
            if (!edit.Success)
                return edit;

            PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.ResolveAndMaterialize(edit.PathModel, TrackWorld);
            // Local model checks still allow correcting an unresolved imported draft. A missing route must not
            // become a whole-model veto on annotation repair; normal Save remains strict.
            if (!materialization.PersistenceAllowed)
                return edit;

            PathRouteDiagnostic diagnostic = FindNewSimulatorEventDiagnostic(sourceModel, edit.PathModel, materialization, edit.ChangedNodeIndexes);
            return diagnostic == null ? edit
                : PathEditResult.Failed(PathPersistenceValidationPolicy.DiagnosticMessage(diagnostic), sourceModel);
        }

        private PathRouteDiagnostic FindNewSimulatorEventDiagnostic(PathModel sourceModel, PathModel tentativeModel,
            PathPersistenceValidationResult materialization, ImmutableArray<int> changedNodeIndexes)
        {
            ImmutableArray<PathRouteDiagnostic> prospectiveDiagnostics = PathPersistenceValidationPolicy.GetSimulatorEventDiagnostics(materialization.PathModel, TrackWorld);
            if (!prospectiveDiagnostics.Any(IsSimulatorEventDiagnostic))
                return null;

            PathPersistenceValidationResult baseline = PathPersistenceValidationPolicy.ResolveAndMaterialize(sourceModel, TrackWorld);
            List<(PathRouteDiagnostic Diagnostic, int AuthoredNodeIndex)> existing = baseline.PersistenceAllowed
                ? PathPersistenceValidationPolicy.GetSimulatorEventDiagnostics(baseline.PathModel, TrackWorld).Where(IsSimulatorEventDiagnostic)
                    .Select(diagnostic => (diagnostic, PathPersistenceValidationPolicy.RemapSimulatorEventDiagnostic(sourceModel, baseline, diagnostic).NodeIndex)).ToList()
                : PathPersistenceValidationPolicy.GetSimulatorEventDiagnostics(sourceModel).AddRange(GetAuthoredSimulatorEventDiagnostics(sourceModel))
                    .Where(diagnostic => IsSimulatorEventDiagnostic(diagnostic) && diagnostic.NodeIndex >= 0)
                    .DistinctBy(diagnostic => (diagnostic.Code, diagnostic.NodeIndex)).Select(diagnostic => (diagnostic, diagnostic.NodeIndex)).ToList();
            foreach (PathRouteDiagnostic diagnostic in prospectiveDiagnostics.Where(IsSimulatorEventDiagnostic))
            {
                PathRouteDiagnostic mapped = PathPersistenceValidationPolicy.RemapSimulatorEventDiagnostic(tentativeModel, materialization, diagnostic);
                int sourceIndex = SourceEventNodeIndex(sourceModel, tentativeModel, mapped.NodeIndex, changedNodeIndexes);
                int existingIndex = existing.FindIndex(previous => previous.Diagnostic.Code == diagnostic.Code
                    && (sourceIndex >= 0 && previous.AuthoredNodeIndex >= 0
                        ? previous.AuthoredNodeIndex == sourceIndex
                        : baseline.PersistenceAllowed && (mapped.NodeIndex < 0 || sourceIndex >= 0)
                            && SameGeneratedEventOccurrence(baseline.PathModel, previous.Diagnostic.NodeIndex,
                            materialization.PathModel, diagnostic.NodeIndex)));
                if (existingIndex < 0)
                    return mapped;

                existing.RemoveAt(existingIndex);
            }

            return null;
        }

        private static bool SameGeneratedEventOccurrence(PathModel baseline, int baselineIndex, PathModel prospective, int prospectiveIndex)
        {
            PathNode previous = baseline.PathNodes[baselineIndex];
            PathNode current = prospective.PathNodes[prospectiveIndex];
            bool SameEvent(PathNode node) => node != null && node.NodeIndex == previous.NodeIndex
                && node.Location.Equals(previous.Location) && node.NodeType == previous.NodeType && Equals(node.WaitInfo, previous.WaitInfo);

            // A generated occurrence is comparison identity, not proof of an authored UI target. Keep its
            // ordinal among identical events and consume each diagnostic once; never collapse duplicates.
            return SameEvent(current)
                && baseline.PathNodes.Take(baselineIndex).Count(SameEvent) == prospective.PathNodes.Take(prospectiveIndex).Count(SameEvent);
        }

        private static int SourceEventNodeIndex(PathModel sourceModel, PathModel tentativeModel, int nodeIndex, ImmutableArray<int> changedNodeIndexes)
        {
            // ponytail: repeated occurrence matching is O(n²); expose generator provenance if large-path profiling warrants it.
            ImmutableArray<PathNode> source = sourceModel.PathNodes;
            ImmutableArray<PathNode> tentative = tentativeModel.PathNodes;
            if (nodeIndex < 0 || nodeIndex >= tentative.Length || tentative[nodeIndex] == null)
                return -1;

            int sourceIndex = -1;
            for (int i = 0; i < source.Length; i++)
            {
                if (!ReferenceEquals(source[i], tentative[nodeIndex]))
                    continue;
                if (sourceIndex >= 0)
                    return -1;
                sourceIndex = i;
            }
            if (sourceIndex >= 0)
                return tentative.Count(node => ReferenceEquals(node, tentative[nodeIndex])) == 1 ? sourceIndex : -1;

            // Moves and annotations replace the target but preserve occurrence indexes and all path links.
            if (source.Length == tentative.Length && !changedNodeIndexes.IsDefaultOrEmpty
                && changedNodeIndexes.Contains(nodeIndex)
                && Enumerable.Range(0, source.Length).All(index => source[index] != null && tentative[index] != null
                    && (ReferenceEquals(source[index], tentative[index]) || changedNodeIndexes.Contains(index))
                    && source[index].NextMainNode == tentative[index].NextMainNode
                    && source[index].NextSidingNode == tentative[index].NextSidingNode))
                return nodeIndex;

            // A single via insertion/removal clones the remaining nodes to reindex links. Only recognize the
            // known offset when every retained authored payload is unchanged; never match a newly inserted node.
            int difference = tentative.Length - source.Length;
            if (changedNodeIndexes.IsDefaultOrEmpty || changedNodeIndexes.Length != 1 || Math.Abs(difference) != 1)
                return -1;
            int changedIndex = changedNodeIndexes[0];
            if (changedIndex < 0 || changedIndex >= (difference > 0 ? tentative.Length : source.Length)
                || difference > 0 && nodeIndex == changedIndex)
                return -1;

            for (int index = 0; index < tentative.Length; index++)
            {
                if (difference > 0 && index == changedIndex)
                    continue;
                int originalIndex = index < changedIndex ? index : index - difference;
                PathNode original = source[originalIndex];
                PathNode retained = tentative[index];
                if (original == null || retained == null || original with
                {
                    NextMainNode = retained.NextMainNode,
                    NextSidingNode = retained.NextSidingNode,
                } != retained)
                    return -1;
            }

            return nodeIndex < changedIndex ? nodeIndex : nodeIndex - difference;
        }

        private static bool IsSimulatorEventDiagnostic(PathRouteDiagnostic diagnostic)
        {
            return diagnostic.Code is PathRouteDiagnosticCode.UnsupportedFirstMainEvent
                or PathRouteDiagnosticCode.UnsupportedJunctionEvent
                or PathRouteDiagnosticCode.UnsupportedCombinedWaitReversal
                or PathRouteDiagnosticCode.UnsupportedPassingInteriorEvent
                or PathRouteDiagnosticCode.UnsupportedProjectedMainEvent
                or PathRouteDiagnosticCode.MultipleReversalsInContinuousVector;
        }

        /// <summary>
        /// Inserts a via point after the node at <paramref name="afterNodeIndex"/> and immediately starts the map
        /// placement interaction for it, so the user positions the new node by clicking the map. Canceling the
        /// placement also removes the inserted node.
        /// </summary>
        public PathEditResult BeginViaPointPlacement(int afterNodeIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            ImmutableArray<PathNode> nodes = currentModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            if (afterNodeIndex < 0 || afterNodeIndex >= nodes.Length)
                return PathEditResult.Failed($"Node index {afterNodeIndex} is out of range.", currentModel);

            // The new node starts on the anchor of its predecessor; the placement interaction moves it to the
            // location the user picks on the map.
            PathNode anchor = new PathNode(nodes[afterNodeIndex].Location) { NodeIndex = nodes[afterNodeIndex].NodeIndex };
            return BeginViaPointPlacementAt(afterNodeIndex, anchor);
        }

        public PathEditResult BeginViaPointPlacementAt(int afterNodeIndex, PathNode anchor)
        {
            ArgumentNullException.ThrowIfNull(anchor);

            PathModel currentModel = TryGetEditablePathModel();
            if (stopped)
                return PathEditResult.Failed("No path placement is active.", currentModel);
            if (HasPendingRouteCandidateInteraction)
                return PendingRouteCandidateEditFailure(currentModel);

            ImmutableArray<PathNode> nodes = currentModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            if (afterNodeIndex < 0 || afterNodeIndex >= nodes.Length)
                return PathEditResult.Failed($"Node index {afterNodeIndex} is out of range.", currentModel);

            PathEditResult result = PathModelEditor.InsertViaPoint(currentModel, afterNodeIndex, anchor, false);
            if (!result.Success)
                return result;

            pendingViaSourceModel = currentModel;
            pendingViaSourceEditMode = EditMode;
            pendingViaSourceUnsavedChanges = unsavedChanges;
            path = result.PathModel;
            currentPathModel = result.PathModel;
            RestorePath(result.PathModel, EditMode);
            unsavedChanges = true;

            int viaNodeIndex = afterNodeIndex + 1;
            if (!BeginMoveNode(viaNodeIndex))
            {
                RestorePendingViaSource();
                return PathEditResult.Failed($"Cannot place via point {viaNodeIndex}.", currentModel);
            }

            pendingViaNodeIndex = viaNodeIndex;
            return result;
        }

        /// <summary>
        /// Inserts a via anchor at a snapped map location, resolves both spans adjacent to it, and commits the
        /// materialized result as one undoable edit. Ambiguous spans are previewed for candidate selection and do
        /// not change the committed path.
        /// </summary>
        public PathEditorCommandResult AddViaPointHereCommand(int afterNodeIndex, PathNode anchor, bool isJunction)
        {
            ArgumentNullException.ThrowIfNull(anchor);

            PathModel currentModel = TryGetEditablePathModel();
            if (currentModel == null)
                return PathEditorCommandResult.Failed("No editable path is currently loaded.", null);
            if (HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.FromPathEditResult(PendingRouteCandidateEditFailure(currentModel));

            PathSpanCommitResult spanCommit = ResolveAnchorSpan(currentModel,
                model => PathModelEditor.InsertViaPoint(model, afterNodeIndex, anchor, isJunction));
            switch (spanCommit.Status)
            {
                case PathSpanCommitStatus.Resolved:
                    PathEditResult committed = ApplyUndoableEdit(_ => PathEditResult.Succeeded(
                        "Via point added and adjacent spans resolved.", spanCommit.PathModel, spanCommit.ChangedNodeIndexes));
                    return PathEditorCommandResult.FromPathEditResult(committed);
                case PathSpanCommitStatus.Ambiguous:
                    BeginPendingAmbiguousSpanCommit(currentModel, spanCommit);
                    return PathEditorCommandResult.Failed(spanCommit.Message, currentModel);
                default:
                    return PathEditorCommandResult.Failed(spanCommit.Message, currentModel);
            }
        }

        /// <summary>Removes the via point at <paramref name="nodeIndex"/> and records an undo snapshot.</summary>
        public PathEditResult RemoveViaPoint(int nodeIndex)
        {
            return ApplySelectedNodeEdit(nodeIndex, model => EvaluateViaPointRemoval(model, nodeIndex));
        }

        private PathEditResult EvaluateViaPointRemoval(PathModel sourceModel, int nodeIndex)
        {
            PathEditResult edit = PathModelEditor.RemoveViaPoint(sourceModel, nodeIndex);
            if (!edit.Success || !sourceModel.PathNodes.Any(node => node.NextSidingNode >= 0))
                return edit;

            PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ResolveAndMaterialize(edit.PathModel, TrackWorld);
            if (!validation.PersistenceAllowed)
                return PathEditResult.Failed(validation.FailureMessage, sourceModel);

            PathPersistenceValidationResult verification = PathPersistenceValidationPolicy.ResolveAndMaterialize(validation.PathModel, TrackWorld);
            return verification.PersistenceAllowed
                ? PathEditResult.Succeeded(edit.Message, verification.PathModel, verification.ChangedNodeIndexes)
                : PathEditResult.Failed(verification.FailureMessage, sourceModel);
        }

        /// <summary>Begins selecting a later main-route node for a new single-level passing branch.</summary>
        public PathEditorCommandResult BeginPassingBranchCommand(int startNodeIndex)
        {
            PathModel model = TryGetEditablePathModel();
            if (!CanBeginPassingBranch(startNodeIndex))
                return PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("Select a main-route start with an available strictly separated rejoin; at most two passing branches can be authored."), model);

            pendingPassingBranchStartNodeIndex = startNodeIndex;
            pendingPassingBranchSourceModel = model;
            passingBranchInteractionRevision++;
            SelectAuthoredNode(startNodeIndex);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded("Select a later main-route node to rejoin the passing branch.", model);
        }

        /// <summary>Creates the selected single-level passing branch after resolver validation succeeds.</summary>
        public PathEditorCommandResult CompletePassingBranchCommand(int rejoinNodeIndex)
        {
            PathModel model = TryGetEditablePathModel();
            if (pendingGuidedPassingBranch != null)
                return PathEditorCommandResult.FromPathEditResult(PendingRouteCandidateEditFailure(model));
            int startNodeIndex = pendingPassingBranchStartNodeIndex;
            if (startNodeIndex < 0 || model == null)
                return PathEditorCommandResult.Failed("Select a passing-branch start before selecting its rejoin node.", model);
            if (!ReferenceEquals(model, pendingPassingBranchSourceModel))
            {
                ClearPassingBranchRejoinSelection();
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditorCommandResult.Failed("The path changed while the passing-branch rejoin was pending; the selection was canceled.", model);
            }

            PathEditResult authored = PathModelEditor.CreatePassingBranch(model, startNodeIndex, rejoinNodeIndex);
            if (!authored.Success)
                return PathEditorCommandResult.FromPathEditResult(authored);

            PassingBranchCompletionEvaluation evaluation = EvaluatePassingBranchCompletion(model, startNodeIndex, rejoinNodeIndex);
            PathRouteResolution resolution = evaluation.Resolution;
            ResolvedPathSpan incompleteMainSpan = resolution.MainRoute?.Spans.FirstOrDefault(span => span.Status != PathRouteSpanStatus.Resolved);
            if (incompleteMainSpan != null)
            {
                string state = incompleteMainSpan.Status == PathRouteSpanStatus.Ambiguous ? "ambiguous" : "unresolved";
                return PathEditorCommandResult.Failed(
                    $"The main path span from node {incompleteMainSpan.FromNodeIndex} to node {incompleteMainSpan.ToNodeIndex} is {state}; repair or re-resolve the main path before adding a passing branch.",
                    model);
            }

            if (!PreservesExistingPassingRoutes(ResolveCurrent(model), resolution, startNodeIndex, out ResolvedPathRoute passingRoute))
                return PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("Adding a passing branch must preserve the main route and every existing passing branch."), model);

            ResolvedPathSpan ambiguousSpan = passingRoute?.Spans.FirstOrDefault(span => span.Status == PathRouteSpanStatus.Ambiguous || span.Candidates.Length > 1);
            if (ambiguousSpan != null)
            {
                pendingPassingBranchCandidate = new PendingPassingBranchCandidate(model, startNodeIndex, rejoinNodeIndex, ambiguousSpan);
                ClearPassingBranchRejoinSelection();
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditorCommandResult.Failed("The passing branch has equal-cost routes; select a route candidate to preview and accept it.", model);
            }
            if (!resolution.IsValid || passingRoute == null || passingRoute.Spans.Any(span => span.Status != PathRouteSpanStatus.Resolved))
            {
                string message = !resolution.IsValid
                    ? "The selected passing branch could not be resolved."
                    : "The selected passing branch is ambiguous or unresolved; add a supported route candidate before committing it.";
                return PathEditorCommandResult.Failed(message, model);
            }

            PathEditResult materialization = MaterializePassingBranch(model, authored.PathModel, resolution, startNodeIndex, PathRouteResolverOptions.Default);
            if (!materialization.Success)
                return PathEditorCommandResult.FromPathEditResult(materialization);

            ClearPassingBranchRejoinSelection();
            PathEditResult committed = ApplySelectedNodeEdit(startNodeIndex, _ => PathEditResult.Succeeded(
                "Passing branch created and resolved.", materialization.PathModel, materialization.ChangedNodeIndexes), true);
            return PathEditorCommandResult.FromPathEditResult(committed);
        }

        private PassingBranchCompletionEvaluation EvaluatePassingBranchCompletion(PathModel model, int startNodeIndex, int rejoinNodeIndex)
        {
            PathEditResult authored = PathModelEditor.CreatePassingBranch(model, startNodeIndex, rejoinNodeIndex);
            if (!authored.Success)
                return new PassingBranchCompletionEvaluation(false, null);

            PathRouteResolution resolution = PathRouteResolver.Resolve(authored.PathModel, TrackWorld,
                PathRouteResolverOptions.Default, CancellationToken.None);
            if (!PreservesExistingPassingRoutes(ResolveCurrent(model), resolution, startNodeIndex, out ResolvedPathRoute passingRoute))
                return new PassingBranchCompletionEvaluation(false, resolution);

            bool hasCandidate = passingRoute?.Spans.Any(span => span.Status == PathRouteSpanStatus.Ambiguous || span.Candidates.Length > 1) == true;
            bool resolved = resolution.IsValid && passingRoute != null && passingRoute.Spans.All(span => span.Status == PathRouteSpanStatus.Resolved);
            return new PassingBranchCompletionEvaluation(hasCandidate || resolved, resolution);
        }

        private PathEditResult MaterializePassingBranch(PathModel sourceModel, PathModel tentativeModel,
            PathRouteResolution resolution, int startNodeIndex, PathRouteResolverOptions options)
        {
            return MaterializePassingBranch(sourceModel, ResolveCurrent(sourceModel), tentativeModel, resolution,
                startNodeIndex, TrackWorld, options, CancellationToken.None);
        }

        private static PathEditResult MaterializePassingBranch(PathModel sourceModel, PathRouteResolution sourceResolution,
            PathModel tentativeModel, PathRouteResolution resolution, int startNodeIndex, TrackWorld world,
            PathRouteResolverOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!resolution.IsValid
                || !PreservesExistingPassingRoutes(sourceResolution, resolution, startNodeIndex, out ResolvedPathRoute addedRoute)
                || addedRoute.Spans.IsEmpty || addedRoute.Spans.Any(span => span.Status != PathRouteSpanStatus.Resolved || span.Candidates.IsEmpty))
                return PathEditResult.Failed("Adding a passing branch must preserve the main route and every existing passing branch.", sourceModel);

            // Generation has no cancellation API. Drain its actual work and check cancellation on both sides.
            cancellationToken.ThrowIfCancellationRequested();
            PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.MaterializeResolvedPath(tentativeModel, resolution, world);
            cancellationToken.ThrowIfCancellationRequested();
            if (!materialization.PersistenceAllowed)
                return PathEditResult.Failed(materialization.FailureMessage, sourceModel);

            PathRouteResolution verification = PathRouteResolver.Resolve(materialization.PathModel, world, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!verification.IsValid || verification.MainRoute == null
                || !resolution.MainRoute.HasSamePhysicalTraversal(verification.MainRoute)
                || !TryGetOrderedPassingRoutes(resolution, out var selectedRoutes)
                || !TryGetOrderedPassingRoutes(verification, out var verifiedRoutes)
                || selectedRoutes.Length != verifiedRoutes.Length
                || !selectedRoutes.Zip(verifiedRoutes).All(pair => SamePassingEndpoints(pair.First, pair.Second)
                    && pair.First.Route.HasSamePhysicalTraversal(pair.Second.Route))
                || !PathPersistenceValidationPolicy.GetSimulatorEventDiagnostics(materialization.PathModel).IsEmpty
                || !PathSimulatorEventCompatibility.ValidateProjection(materialization.PathModel, verification, world).IsEmpty)
                return PathEditResult.Failed("Passing-branch materialization did not preserve the selected route or supported events.", sourceModel);

            int ownerOrdinal = Enumerable.Range(0, selectedRoutes.Length).Single(index => selectedRoutes[index].Route.StartNodeIndex == startNodeIndex);
            int updatedStartNodeIndex = verifiedRoutes[ownerOrdinal].Route.StartNodeIndex;
            ImmutableArray<int> changed = ImmutableArray.Create(updatedStartNodeIndex).AddRange(
                materialization.ChangedNodeIndexes.Where(index => index != updatedStartNodeIndex));
            return PathEditResult.Succeeded("Passing-branch preview resolved.", materialization.PathModel, changed);
        }

        private static bool PreservesExistingPassingRoutes(PathRouteResolution source, PathRouteResolution authored,
            int addedStartNodeIndex, out ResolvedPathRoute addedRoute)
        {
            addedRoute = null;
            if (source.MainRoute == null || authored.MainRoute == null
                || !source.MainRoute.HasSamePhysicalTraversal(authored.MainRoute)
                || !TryGetOrderedPassingRoutes(source, out var sourceRoutes)
                || !TryGetOrderedPassingRoutes(authored, out var authoredRoutes)
                || authoredRoutes.Length != sourceRoutes.Length + 1)
                return false;

            var added = authoredRoutes.Where(item => item.Route.StartNodeIndex == addedStartNodeIndex).ToImmutableArray();
            if (added.Length != 1)
                return false;

            var existing = authoredRoutes.Where(item => item.Route.StartNodeIndex != addedStartNodeIndex).ToImmutableArray();
            if (!sourceRoutes.Zip(existing).All(pair => SamePassingEndpoints(pair.First, pair.Second)
                && pair.First.Route.HasSamePhysicalTraversal(pair.Second.Route)))
                return false;

            addedRoute = added[0].Route;
            return true;
        }

        // Match physical endpoint occurrences in linked main order. Generator/via remapping changes authored
        // indexes and span boundaries, so neither array order nor raw indexes identify an owner across models.
        private static bool TryGetOrderedPassingRoutes(PathRouteResolution resolution,
            out ImmutableArray<(ResolvedPathRoute Route, PathRouteAnchor Start, PathRouteAnchor Rejoin)> routes)
        {
            routes = ImmutableArray<(ResolvedPathRoute, PathRouteAnchor, PathRouteAnchor)>.Empty;
            if (resolution.MainRoute == null || resolution.MainRoute.Spans.IsEmpty)
                return false;

            int[] mainIndexes = new[] { resolution.MainRoute.StartNodeIndex }
                .Concat(resolution.MainRoute.Spans.Select(span => span.ToNodeIndex)).ToArray();
            if (mainIndexes.Distinct().Count() != mainIndexes.Length)
                return false;

            Dictionary<int, int> positions = mainIndexes.Select((index, ordinal) => (index, ordinal))
                .ToDictionary(item => item.index, item => item.ordinal);
            Dictionary<int, PathRouteAnchor> anchors = resolution.AuthoredNodeAnchors.ToDictionary(anchor => anchor.AuthoredNodeIndex);
            if (mainIndexes.Any(index => !anchors.ContainsKey(index)))
                return false;

            var ordered = ImmutableArray.CreateBuilder<(ResolvedPathRoute Route, PathRouteAnchor Start, PathRouteAnchor Rejoin)>();
            foreach (ResolvedPathRoute route in resolution.PassingRoutes)
            {
                if (!positions.TryGetValue(route.StartNodeIndex, out int startPosition)
                    || !positions.TryGetValue(route.EndNodeIndex, out int rejoinPosition) || rejoinPosition <= startPosition)
                    return false;

                PathRouteAnchor start = anchors[route.StartNodeIndex];
                PathRouteAnchor rejoin = anchors[route.EndNodeIndex];
                if (mainIndexes.Count(index => SamePhysicalAnchor(anchors[index], start)) != 1
                    || mainIndexes.Count(index => SamePhysicalAnchor(anchors[index], rejoin)) != 1)
                    return false;

                ordered.Add((route, start, rejoin));
            }

            routes = ordered.OrderBy(item => positions[item.Route.StartNodeIndex]).ToImmutableArray();
            for (int ordinal = 1; ordinal < routes.Length; ordinal++)
            {
                if (positions[routes[ordinal - 1].Route.EndNodeIndex] >= positions[routes[ordinal].Route.StartNodeIndex])
                    return false;
            }
            return true;
        }

        private static bool SamePassingEndpoints((ResolvedPathRoute Route, PathRouteAnchor Start, PathRouteAnchor Rejoin) first,
            (ResolvedPathRoute Route, PathRouteAnchor Start, PathRouteAnchor Rejoin) second)
        {
            return SamePhysicalAnchor(first.Start, second.Start) && SamePhysicalAnchor(first.Rejoin, second.Rejoin);
        }

        private static bool SamePhysicalAnchor(PathRouteAnchor first, PathRouteAnchor second)
        {
            return first.TrackNodeIndex == second.TrackNodeIndex && first.TrackVectorSectionIndex == second.TrackVectorSectionIndex
                && first.Location == second.Location;
        }

        private readonly record struct PassingBranchCompletionEvaluation
        {
            /// <summary>Whether the quick branch can resolve or offer a candidate.</summary>
            public bool CanComplete { get; init; }
            /// <summary>The whole-path evaluation used by quick completion.</summary>
            public PathRouteResolution Resolution { get; init; }

            public PassingBranchCompletionEvaluation(bool canComplete, PathRouteResolution resolution)
            {
                CanComplete = canComplete;
                Resolution = resolution;
            }
        }

        /// <summary>Selects only the structural rejoin, then starts placement of one private forced passing via.</summary>
        public PathEditorCommandResult RejoinPassingBranchWithViaCommand(int rejoinNodeIndex)
        {
            if (!CanRejoinPassingBranchWithVia(rejoinNodeIndex))
                return PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("Select a later main-route node before placing a passing-branch via."), currentPathModel);

            int startNodeIndex = pendingPassingBranchStartNodeIndex;
            PathModel sourceModel = pendingPassingBranchSourceModel;
            ClearPassingBranchRejoinSelection();
            pendingGuidedPassingBranch = new PendingGuidedPassingBranch(sourceModel, CompositionRevision,
                ++passingBranchInteractionRevision, startNodeIndex, rejoinNodeIndex);
            placementMode = PathEditorPlacementMode.PassingBranchVia;
            UseStandaloneActivePathPointPreview = true;
            InitializeStandalonePathPointPreview();
            ActivatePathPlacementInput();
            ClearPreviewedRouteCandidate();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded(CatalogManager.Catalog.GetString("Choose one passing-branch via on the track, preview it, then confirm."), sourceModel);
        }

        private bool OwnsGuidedPassingDraft(PendingGuidedPassingBranch draft)
        {
            return !stopped && draft != null && ReferenceEquals(pendingGuidedPassingBranch, draft)
                && ReferenceEquals(currentPathModel, draft.SourceModel) && CompositionRevision == draft.SourceRevision;
        }

        /// <summary>Captures immutable candidate structure; preview-only progression does not replace it.</summary>
        internal GuidedPassingCandidatePreviewWitness CaptureGuidedPassingCandidatePreviewWitness()
        {
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            PassingBranchAuthoringPhase phase = PassingBranchPhase;
            return OwnsGuidedPassingDraft(draft) && !IsSaveInProgress && phase == PassingBranchAuthoringPhase.SelectingCandidate
                ? new GuidedPassingCandidatePreviewWitness(draft.InteractionRevision, draft.TentativeModel, draft.Resolution, phase)
                : null;
        }

        /// <summary>Rejects replaced drafts, via changes and accepted-leg candidate reorderings on the game thread.</summary>
        internal bool IsCurrentGuidedPassingCandidatePreview(GuidedPassingCandidatePreviewWitness witness)
        {
            ArgumentNullException.ThrowIfNull(witness);
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            return OwnsGuidedPassingDraft(draft) && !IsSaveInProgress
                && witness.Phase == PassingBranchAuthoringPhase.SelectingCandidate && PassingBranchPhase == witness.Phase
                && draft.InteractionRevision == witness.InteractionRevision
                && ReferenceEquals(draft.TentativeModel, witness.TentativeModel) && ReferenceEquals(draft.Resolution, witness.Resolution);
        }

        private void RestoreGuidedPassingPlacementInput()
        {
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            if (draft != null && ReferenceEquals(currentPathModel, draft.SourceModel) && CompositionRevision == draft.SourceRevision)
                RestorePathPlacementInput();
        }

        /// <summary>Previews one snapped forced via and its complete correlated branch without publishing a draft.</summary>
        public PathEditorCommandResult PreviewPassingBranchViaCommand(PathNode anchor, bool isJunction)
        {
            ArgumentNullException.ThrowIfNull(anchor);
            CancelInteractivePreview();
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            if (!IsPlacingPassingBranchVia || !OwnsGuidedPassingDraft(draft))
                return PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("The guided passing-branch interaction is no longer current."), currentPathModel);

            GuidedPassingViaEvaluation evaluation = EvaluateGuidedPassingVia(draft.SourceModel, ResolveCurrent(draft.SourceModel),
                draft.StartNodeIndex, draft.RejoinNodeIndex, anchor, isJunction, TrackWorld, GuidedPassingOptions, CancellationToken.None);
            if (!OwnsGuidedPassingDraft(draft))
                return PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("The guided passing-branch interaction is no longer current."), currentPathModel);

            PathEditorCommandResult result = ApplyGuidedPassingViaPreview(draft, anchor, evaluation);
            if (result.Success)
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath, result));
            return result;
        }

        private static GuidedPassingViaEvaluation EvaluateGuidedPassingVia(PathModel sourceModel, PathRouteResolution sourceResolution,
            int startNodeIndex, int rejoinNodeIndex, PathNode anchor, bool isJunction, TrackWorld world,
            PathRouteResolverOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PathEditResult branch = PathModelEditor.CreatePassingBranch(sourceModel, startNodeIndex, rejoinNodeIndex);
            if (!branch.Success)
                return new GuidedPassingViaEvaluation(null, null, null, ImmutableHashSet<int>.Empty, PathEditorCommandResult.FromPathEditResult(branch));
            PathEditResult via = PathModelEditor.InsertPassingBranchViaPoint(branch.PathModel, startNodeIndex, anchor, isJunction);
            if (!via.Success)
                return new GuidedPassingViaEvaluation(null, null, null, ImmutableHashSet<int>.Empty, PathEditorCommandResult.FromPathEditResult(via));

            PathRouteResolution resolution = PathRouteResolver.ResolveSelectedPassingRoutes(via.PathModel, world,
                options, startNodeIndex, ImmutableDictionary<int, ResolvedRouteCandidate>.Empty, cancellationToken);
            PathEditResult preview = MaterializeGuidedPassingDraft(sourceModel, sourceResolution, startNodeIndex,
                via.PathModel, resolution, world, options, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!preview.Success)
                return new GuidedPassingViaEvaluation(via.PathModel, resolution, null, ImmutableHashSet<int>.Empty, PathEditorCommandResult.FromPathEditResult(preview));

            ImmutableHashSet<int> requiredSpans = resolution.PassingRoutes.Single(route => route.StartNodeIndex == startNodeIndex)
                .Spans.Where(span => span.Candidates.Length > 1).Select(span => span.FromNodeIndex).ToImmutableHashSet();
            return new GuidedPassingViaEvaluation(via.PathModel, resolution, preview.PathModel, requiredSpans,
                PathEditorCommandResult.Succeeded("Passing-branch via previewed; confirm this via or choose another track location.", sourceModel));
        }

        private PathEditorCommandResult ApplyGuidedPassingViaPreview(PendingGuidedPassingBranch draft, PathNode anchor,
            GuidedPassingViaEvaluation evaluation)
        {
            if (!evaluation.Result.Success)
                return evaluation.Result;

            draft.TentativeModel = evaluation.TentativeModel;
            draft.ViaAnchor = anchor;
            draft.Resolution = evaluation.Resolution;
            draft.RequiredSpanSources = evaluation.RequiredSpanSources;
            draft.CandidateSelections.Clear();
            passingBranchInteractionRevision++;
            SetPreviewPath(evaluation.PreviewModel);
            ClearPreviewedRouteCandidate();
            return evaluation.Result;
        }

        private readonly record struct GuidedPassingViaEvaluation
        {
            /// <summary>The privately authored via model, never published by the worker.</summary>
            public PathModel TentativeModel { get; init; }
            /// <summary>The whole-branch correlated candidate resolution.</summary>
            public PathRouteResolution Resolution { get; init; }
            /// <summary>The verified materialized render preview.</summary>
            public PathModel PreviewModel { get; init; }
            /// <summary>The ambiguous legs requiring explicit acceptance after confirmation.</summary>
            public ImmutableHashSet<int> RequiredSpanSources { get; init; }
            /// <summary>The actual evaluation outcome, localized only by presentation.</summary>
            public PathEditorCommandResult Result { get; init; }

            /// <summary>Captures evaluation output independently of mutable editor and draft state.</summary>
            public GuidedPassingViaEvaluation(PathModel tentativeModel, PathRouteResolution resolution, PathModel previewModel,
                ImmutableHashSet<int> requiredSpanSources, PathEditorCommandResult result)
            {
                TentativeModel = tentativeModel;
                Resolution = resolution;
                PreviewModel = previewModel;
                RequiredSpanSources = requiredSpanSources;
                Result = result;
            }
        }

        private sealed class GuidedPassingHoverCapture
        {
            /// <summary>The exact draft identity used only by owner completion.</summary>
            public PendingGuidedPassingBranch Draft { get; }
            /// <summary>The committed source frozen before runner admission.</summary>
            public PathModel SourceModel { get; }
            /// <summary>The committed source's cached resolution, acquired on the owner.</summary>
            public PathRouteResolution SourceResolution { get; }
            /// <summary>The load/edit revision which owns the source.</summary>
            public long SourceRevision { get; }
            /// <summary>The fixed structural interaction revision at capture.</summary>
            public long InteractionRevision { get; }
            /// <summary>The previous authored draft identity used only by owner completion.</summary>
            public PathModel TentativeModel { get; }
            /// <summary>The previous candidate structure used only by owner completion.</summary>
            public PathRouteResolution Resolution { get; }
            /// <summary>The unchanged main-route departure.</summary>
            public int StartNodeIndex { get; }
            /// <summary>The unchanged structural rejoin.</summary>
            public int RejoinNodeIndex { get; }
            /// <summary>The immutable snapped target, not the mutable active pointer.</summary>
            public PathNode Anchor { get; }
            /// <summary>Whether the snapped target is a junction.</summary>
            public bool IsJunction { get; }
            /// <summary>The runtime world borrowed for the full admitted evaluation.</summary>
            public TrackWorld World { get; }
            /// <summary>The placement mode which admitted this hover.</summary>
            public PathEditorPlacementMode PlacementMode { get; }
            /// <summary>The map input mode which admitted this hover.</summary>
            public ToolboxContentMode ContentMode { get; }
            /// <summary>The generation assigned before the runner can queue the launch.</summary>
            public int Generation { get; }

            /// <summary>Freezes owner state; evaluation receives only the immutable value properties.</summary>
            public GuidedPassingHoverCapture(PendingGuidedPassingBranch draft, PathRouteResolution sourceResolution,
                PathNode anchor, bool isJunction, TrackWorld world, PathEditorPlacementMode placementMode,
                ToolboxContentMode contentMode, int generation)
            {
                Draft = draft;
                SourceModel = draft.SourceModel;
                SourceResolution = sourceResolution;
                SourceRevision = draft.SourceRevision;
                InteractionRevision = draft.InteractionRevision;
                TentativeModel = draft.TentativeModel;
                Resolution = draft.Resolution;
                StartNodeIndex = draft.StartNodeIndex;
                RejoinNodeIndex = draft.RejoinNodeIndex;
                Anchor = anchor;
                IsJunction = isJunction;
                World = world;
                PlacementMode = placementMode;
                ContentMode = contentMode;
                Generation = generation;
            }
        }

        private PathEditResult ConfirmPassingBranchVia()
        {
            CancelInteractivePreview();
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            if (!OwnsGuidedPassingDraft(draft) || draft.TentativeModel == null)
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("Preview a valid passing-branch via before confirming it."), currentPathModel);

            RestoreGuidedPassingPlacementInput();
            placementMode = PathEditorPlacementMode.None;
            UseStandaloneActivePathPointPreview = false;
            passingBranchInteractionRevision++;
            if (draft.RequiredSpanSources.IsEmpty)
                return CommitGuidedPassingDraft(draft, draft.Resolution);

            ClearPreviewedRouteCandidate();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditResult.Succeeded(CatalogManager.Catalog.GetString("Passing-branch via confirmed; explicitly preview and accept every ambiguous leg."), draft.SourceModel, ImmutableArray<int>.Empty);
        }

        private PathEditResult SelectGuidedPassingCandidate(int fromNodeIndex, int candidateIndex, bool accept)
        {
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            if (!OwnsGuidedPassingDraft(draft) || IsPlacingPassingBranchVia
                || !draft.RequiredSpanSources.Contains(fromNodeIndex))
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("The guided passing-route candidate is no longer current."), currentPathModel);

            ResolvedPathSpan span = draft.Resolution.PassingRoutes.Single(route => route.StartNodeIndex == draft.StartNodeIndex).Spans.FirstOrDefault(item => item.FromNodeIndex == fromNodeIndex);
            if (span == null || candidateIndex < 0 || candidateIndex >= span.Candidates.Length)
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("The guided passing-route candidate is no longer current."), currentPathModel);

            Dictionary<int, ResolvedRouteCandidate> selections = new Dictionary<int, ResolvedRouteCandidate>(draft.CandidateSelections)
            {
                [fromNodeIndex] = span.Candidates[candidateIndex],
            };
            PathRouteResolution resolution = PathRouteResolver.ResolveSelectedPassingRoutes(draft.TentativeModel, TrackWorld,
                GuidedPassingOptions, draft.StartNodeIndex, selections, CancellationToken.None);
            PathEditResult preview = MaterializeGuidedPassingDraft(draft, draft.TentativeModel, resolution);
            if (!preview.Success || !OwnsGuidedPassingDraft(draft))
                return preview.Success
                    ? PathEditResult.Failed(CatalogManager.Catalog.GetString("The guided passing-route candidate is no longer current."), currentPathModel)
                    : preview;

            passingBranchInteractionRevision++;
            SetPreviewPath(preview.PathModel);
            SetPreviewedRouteCandidate(fromNodeIndex, candidateIndex);
            if (!accept)
            {
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditResult.Succeeded(CatalogManager.Catalog.GetString("Guided passing-route candidate previewed; compatible remaining legs are previews only."), draft.SourceModel, ImmutableArray<int>.Empty);
            }

            draft.CandidateSelections[fromNodeIndex] = span.Candidates[candidateIndex];
            draft.Resolution = resolution;
            draft.RequiredSpanSources = draft.RequiredSpanSources.Remove(fromNodeIndex);
            ClearPreviewedRouteCandidate();
            if (draft.RequiredSpanSources.IsEmpty)
                return CommitGuidedPassingDraft(draft, resolution);

            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditResult.Succeeded(CatalogManager.Catalog.GetString("Passing-route leg accepted; explicitly preview and accept the remaining leg."), draft.SourceModel, ImmutableArray<int>.Empty);
        }

        private PathEditResult MaterializeGuidedPassingDraft(PendingGuidedPassingBranch draft, PathModel tentativeModel,
            PathRouteResolution resolution)
        {
            return MaterializeGuidedPassingDraft(draft.SourceModel, ResolveCurrent(draft.SourceModel), draft.StartNodeIndex,
                tentativeModel, resolution, TrackWorld, GuidedPassingOptions, CancellationToken.None);
        }

        private static PathEditResult MaterializeGuidedPassingDraft(PathModel sourceModel, PathRouteResolution sourceResolution,
            int startNodeIndex, PathModel tentativeModel, PathRouteResolution resolution, TrackWorld world,
            PathRouteResolverOptions options, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!resolution.IsValid
                || !PreservesExistingPassingRoutes(sourceResolution, resolution, startNodeIndex, out ResolvedPathRoute passingRoute)
                || passingRoute.Spans.Any(span => span.Status != PathRouteSpanStatus.Resolved || span.Candidates.IsEmpty))
                return PathEditResult.Failed("The forced passing via cannot form a continuous, physically distinct branch with the unchanged main route.", sourceModel);

            // Freeze the correlated render preview without treating its unaccepted legs as user selections.
            PathRouteResolution renderResolution = PathRouteResolver.ResolveSelectedPassingRoutes(tentativeModel, world,
                options, startNodeIndex, passingRoute.Spans.ToDictionary(
                    span => span.FromNodeIndex, span => span.Candidates[0]), cancellationToken);
            return MaterializePassingBranch(sourceModel, sourceResolution, tentativeModel, renderResolution,
                startNodeIndex, world, options, cancellationToken);
        }

        private PathEditResult CommitGuidedPassingDraft(PendingGuidedPassingBranch draft, PathRouteResolution resolution)
        {
            if (!OwnsGuidedPassingDraft(draft))
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("The guided passing-branch interaction is no longer current."), currentPathModel);

            PathEditResult materialization = MaterializeGuidedPassingDraft(draft, draft.TentativeModel, resolution);
            if (!materialization.Success)
                return materialization;
            PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ValidateForPersistence(materialization.PathModel, TrackWorld);
            if (!validation.PersistenceAllowed)
                return PathEditResult.Failed(validation.FailureMessage, draft.SourceModel);

            pendingGuidedPassingBranch = null;
            passingBranchInteractionRevision++;
            ClearMoveNodeState();
            ClearPreviewedRouteCandidate();
            return ApplySelectedNodeEdit(draft.StartNodeIndex, _ => PathEditResult.Succeeded(
                CatalogManager.Catalog.GetString("Guided passing branch created and resolved."), materialization.PathModel, materialization.ChangedNodeIndexes), true);
        }

        /// <summary>Cancels a pending passing-branch rejoin selection without changing the authored model.</summary>
        public PathEditorCommandResult CancelPassingBranchCommand()
        {
            if (pendingGuidedPassingBranch != null)
            {
                RestoreGuidedPassingPlacementInput();
                pendingGuidedPassingBranch = null;
                passingBranchInteractionRevision++;
                ClearMoveNodeState();
                ClearPreviewedRouteCandidate();
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditorCommandResult.Succeeded(CatalogManager.Catalog.GetString("Guided passing-branch interaction canceled."), currentPathModel);
            }
            if (pendingPassingBranchCandidate != null)
            {
                pendingPassingBranchCandidate = null;
                passingBranchInteractionRevision++;
                SetPreviewPath(null);
                ClearPreviewedRouteCandidate();
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditorCommandResult.Succeeded("Passing-route candidate selection canceled.", TryGetEditablePathModel());
            }
            if (pendingPassingBranchStartNodeIndex < 0)
                return PathEditorCommandResult.Failed("No passing-branch selection is active.", TryGetEditablePathModel());

            ClearPassingBranchRejoinSelection();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return PathEditorCommandResult.Succeeded("Passing-branch selection canceled.", TryGetEditablePathModel());
        }

        /// <summary>Removes the supported passing branch that starts at the selected main-route node.</summary>
        public PathEditorCommandResult RemovePassingBranchCommand(int startNodeIndex)
        {
            if (stopped || repairMode || IsPlacementActive || IsSaveInProgress || HasPendingRouteCandidateInteraction)
                return PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("Finish or cancel the active path interaction before editing the path."), TryGetEditablePathModel());

            return PathEditorCommandResult.FromPathEditResult(ApplySelectedNodeEdit(startNodeIndex,
                model => PathModelEditor.RemovePassingBranch(model, startNodeIndex), true));
        }

        /// <summary>
        /// Resolves the current authored path and returns the spans that have several equal-cost route
        /// candidates, so the user can choose the intended route.
        /// </summary>
        public ImmutableArray<ResolvedPathSpan> GetAmbiguousSpans()
        {
            if (pendingGuidedPassingBranch != null)
                return IsPlacingPassingBranchVia ? ImmutableArray<ResolvedPathSpan>.Empty
                    : pendingGuidedPassingBranch.Resolution.PassingRoutes.Single(route => route.StartNodeIndex == pendingGuidedPassingBranch.StartNodeIndex).Spans
                        .Where(span => pendingGuidedPassingBranch.RequiredSpanSources.Contains(span.FromNodeIndex)).ToImmutableArray();
            if (pendingPassingBranchCandidate != null)
                return ImmutableArray.Create(pendingPassingBranchCandidate.Span);

            if (pendingAmbiguousSpanCommit != null)
                return pendingAmbiguousSpanCommit.AmbiguousSpans;

            PathModel currentModel = TryGetEditablePathModel();
            if (currentModel == null)
                return ImmutableArray<ResolvedPathSpan>.Empty;

            PathRouteResolution resolution = ResolveCurrent(currentModel);
            return resolution.MainRoute == null || resolution.MainRoute.Spans.IsDefaultOrEmpty
                ? ImmutableArray<ResolvedPathSpan>.Empty
                : resolution.MainRoute.Spans.Where(span => span.Candidates.Length > 1).ToImmutableArray();
        }

        /// <summary>
        /// Shows the route candidate on the map without changing the authored path. The preview is discarded by
        /// <see cref="ClearRouteCandidatePreview"/> or replaced by the next preview.
        /// </summary>
        public PathEditResult PreviewRouteCandidate(int fromNodeIndex, int candidateIndex)
        {
            if (IsChoosingPathCombination)
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("Finish or cancel the path combination before selecting a connecting route."), currentPathModel);
            if (pendingGuidedPassingBranch != null)
                return SelectGuidedPassingCandidate(fromNodeIndex, candidateIndex, false);
            if (pendingPassingBranchCandidate != null)
            {
                if (!TryGetCurrentPassingBranchCandidate(fromNodeIndex, candidateIndex, out PendingPassingBranchCandidate pending, out PathEditResult failure))
                {
                    return failure;
                }

                PathEditResult passingPreview = BuildPassingBranchCandidateModel(pending, candidateIndex);
                if (passingPreview.Success)
                {
                    SetPreviewPath(passingPreview.PathModel);
                    SetPreviewedRouteCandidate(fromNodeIndex, candidateIndex);
                    OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                }
                return passingPreview;
            }

            if (pendingAmbiguousSpanCommit != null)
            {
                return PreviewPendingRouteCandidate(fromNodeIndex, candidateIndex);
            }

            PathEditResult result = BuildRouteCandidateModel(fromNodeIndex, candidateIndex);
            if (!result.Success)
                return result;

            SetPreviewPath(result.PathModel);
            SetPreviewedRouteCandidate(fromNodeIndex, candidateIndex);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return result;
        }

        /// <summary>Discards an active route candidate preview.</summary>
        public void ClearRouteCandidatePreview()
        {
            if (pendingGuidedPassingBranch != null)
            {
                _ = CancelPassingBranchCommand();
                return;
            }
            if (IsMovingNode || IsChoosingPathCombination)
                return;

            if (pendingAmbiguousSpanCommit != null)
            {
                CancelPendingRouteCandidate();
                return;
            }

            SetPreviewPath(null);
            ClearPreviewedRouteCandidate();
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
        }

        /// <summary>
        /// Commits the route candidate by authoring its intermediary anchors as via points, making the span
        /// unambiguous, and records an undo snapshot.
        /// </summary>
        public PathEditResult AcceptRouteCandidate(int fromNodeIndex, int candidateIndex)
        {
            if (IsChoosingPathCombination)
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("Finish or cancel the path combination before selecting a connecting route."), currentPathModel);
            if (pendingGuidedPassingBranch != null)
                return SelectGuidedPassingCandidate(fromNodeIndex, candidateIndex, true);
            if (pendingPassingBranchCandidate != null)
            {
                if (!TryGetCurrentPassingBranchCandidate(fromNodeIndex, candidateIndex, out PendingPassingBranchCandidate pending, out PathEditResult failure))
                {
                    return failure;
                }

                PathEditResult passingCandidate = BuildPassingBranchCandidateModel(pending, candidateIndex);
                if (!passingCandidate.Success)
                    return passingCandidate;

                pendingPassingBranchCandidate = null;
                PathEditResult committed = ApplySelectedNodeEdit(pending.StartNodeIndex, _ => PathEditResult.Succeeded("Passing-route candidate accepted.", passingCandidate.PathModel, passingCandidate.ChangedNodeIndexes), true);
                if (committed.Success)
                {
                    SetPreviewPath(null);
                    ClearPreviewedRouteCandidate();
                }
                return committed;
            }

            if (pendingAmbiguousSpanCommit != null)
            {
                PathEditResult pendingResult = AcceptPendingRouteCandidate(fromNodeIndex, candidateIndex);
                if (pendingResult.Success)
                    ClearPreviewedRouteCandidate();
                return pendingResult;
            }

            ResolvedRouteCandidate candidate = FindRouteCandidate(fromNodeIndex, candidateIndex);
            if (candidate == null)
                return PathEditResult.Failed($"No route candidate {candidateIndex} exists for the span starting at node {fromNodeIndex}.", TryGetEditablePathModel());

            PathEditResult result = ApplySelectedNodeEdit(fromNodeIndex, model => PathModelEditor.ApplyRouteCandidate(model, fromNodeIndex, candidate));
            if (result.Success)
            {
                SetPreviewPath(null);
                ClearPreviewedRouteCandidate();
            }

            return result;
        }

        private bool TryGetCurrentPassingBranchCandidate(int fromNodeIndex, int candidateIndex, out PendingPassingBranchCandidate pending, out PathEditResult failure)
        {
            pending = pendingPassingBranchCandidate;
            PathModel currentModel = TryGetEditablePathModel();
            if (pending == null)
            {
                failure = PathEditResult.Failed("The selected passing-route candidate is no longer available.", currentModel);
                return false;
            }
            if (!ReferenceEquals(currentModel, pending.SourceModel))
            {
                pendingPassingBranchCandidate = null;
                SetPreviewPath(null);
                ClearPreviewedRouteCandidate();
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                failure = PathEditResult.Failed("The path changed while the passing-route candidate was pending; the candidate was canceled.", currentModel);
                return false;
            }
            if (pending.Span.FromNodeIndex != fromNodeIndex || candidateIndex < 0 || candidateIndex >= pending.Span.Candidates.Length)
            {
                failure = PathEditResult.Failed("The selected passing-route candidate is no longer available.", currentModel);
                return false;
            }

            failure = null;
            return true;
        }

        private PathEditResult BuildPassingBranchCandidateModel(PendingPassingBranchCandidate pending, int candidateIndex)
        {
            PathEditResult branch = PathModelEditor.CreatePassingBranch(pending.SourceModel, pending.StartNodeIndex, pending.RejoinNodeIndex);
            if (!branch.Success)
                return branch;
            PathEditResult anchored = PathModelEditor.AddPassingBranchAnchors(branch.PathModel, pending.StartNodeIndex,
                pending.Span.Candidates[candidateIndex].GeneratedIntermediaryAnchors);
            if (!anchored.Success)
                return anchored;

            PathRouteResolution resolution = PathRouteResolver.Resolve(anchored.PathModel, TrackWorld, PathRouteResolverOptions.Default, CancellationToken.None);
            ResolvedPathRoute passingRoute = resolution.PassingRoutes.FirstOrDefault(route => route.StartNodeIndex == pending.StartNodeIndex);
            ResolvedPathRoute selectedRoute = new ResolvedPathRoute(PathRouteBranchKind.Passing, pending.StartNodeIndex, pending.RejoinNodeIndex,
                ImmutableArray.Create(pending.Span with
                {
                    Status = PathRouteSpanStatus.Resolved,
                    Candidates = ImmutableArray.Create(pending.Span.Candidates[candidateIndex]),
                }));
            if (!resolution.IsValid || passingRoute == null || passingRoute.Spans.IsEmpty
                || passingRoute.Spans.Any(span => span.Status != PathRouteSpanStatus.Resolved || span.Candidates.IsEmpty)
                || !selectedRoute.HasSamePhysicalTraversal(passingRoute))
                return PathEditResult.Failed("The selected passing-route candidate could not be resolved.", pending.SourceModel);

            return MaterializePassingBranch(pending.SourceModel, anchored.PathModel, resolution, pending.StartNodeIndex, PathRouteResolverOptions.Default);
        }

        public PathEditorCommandResult PreviewRouteCandidateCommand(int fromNodeIndex, int candidateIndex)
        {
            PathEditResult result = PreviewRouteCandidate(fromNodeIndex, candidateIndex);
            return result.Success
                ? PathEditorCommandResult.Succeeded($"Previewing route candidate {candidateIndex} for the span starting at node {fromNodeIndex}.", currentPathModel)
                : PathEditorCommandResult.FromPathEditResult(result);
        }

        public PathEditorCommandResult AcceptRouteCandidateCommand(int fromNodeIndex, int candidateIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(AcceptRouteCandidate(fromNodeIndex, candidateIndex));
        }

        public PathEditorCommandResult CycleRouteCandidateCommand(int direction)
        {
            if (direction == 0)
                return PathEditorCommandResult.Failed("A route candidate direction is required.", currentPathModel);

            int fromNodeIndex = previewedRouteCandidateFromNodeIndex;
            int candidateIndex = previewedRouteCandidateIndex;
            ImmutableArray<ResolvedRouteCandidate> candidates = GetSpanCandidates(fromNodeIndex);
            if (candidates.IsDefaultOrEmpty)
            {
                fromNodeIndex = SelectedPathNodeIndex;
                candidates = GetSpanCandidates(fromNodeIndex);
                candidateIndex = -1;
            }

            if (candidates.IsDefaultOrEmpty && (pendingAmbiguousSpanCommit != null
                || pendingPassingBranchCandidate != null || pendingGuidedPassingBranch != null))
            {
                ResolvedPathSpan span = GetAmbiguousSpans().FirstOrDefault();
                if (span != null)
                {
                    fromNodeIndex = span.FromNodeIndex;
                    candidates = span.Candidates;
                    candidateIndex = -1;
                }
            }

            if (candidates.IsDefaultOrEmpty)
                return PathEditorCommandResult.Failed("No route candidates are available.", currentPathModel);

            int nextCandidateIndex = candidateIndex < 0
                ? direction > 0 ? 0 : candidates.Length - 1
                : (candidateIndex + (direction > 0 ? 1 : candidates.Length - 1)) % candidates.Length;
            return PreviewRouteCandidateCommand(fromNodeIndex, nextCandidateIndex);
        }

        public PathEditorCommandResult AcceptPreviewedRouteCandidateCommand()
        {
            if (previewedRouteCandidateFromNodeIndex < 0 || previewedRouteCandidateIndex < 0)
                return PathEditorCommandResult.Failed("Preview a route candidate before accepting it.", currentPathModel);

            return AcceptRouteCandidateCommand(previewedRouteCandidateFromNodeIndex, previewedRouteCandidateIndex);
        }

        public PathEditorCommandResult CancelPathInteractionCommand()
        {
            if (IsChoosingPathCombination)
            {
                ClearPathCombinationPreview();
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditorCommandResult.Succeeded(CatalogManager.Catalog.GetString("Path combination canceled."), currentPathModel);
            }
            if (PassingBranchPhase != PassingBranchAuthoringPhase.Idle)
                return CancelPassingBranchCommand();

            if (pendingAmbiguousSpanCommit != null)
            {
                CancelPendingRouteCandidate();
                ClearPreviewedRouteCandidate();
                return PathEditorCommandResult.Succeeded("Route candidate selection canceled.", currentPathModel);
            }

            if (IsPlacementActive)
                return CancelPlacementCommand();

            if (previewedRouteCandidateFromNodeIndex >= 0)
            {
                ClearRouteCandidatePreview();
                return PathEditorCommandResult.Succeeded("Route candidate preview canceled.", currentPathModel);
            }

            return PathEditorCommandResult.Failed("No path interaction is active.", currentPathModel);
        }

        private void SetPreviewedRouteCandidate(int fromNodeIndex, int candidateIndex)
        {
            previewedRouteCandidateFromNodeIndex = fromNodeIndex;
            previewedRouteCandidateIndex = candidateIndex;
        }

        private void ClearPreviewedRouteCandidate()
        {
            previewedRouteCandidateFromNodeIndex = -1;
            previewedRouteCandidateIndex = -1;
        }

        // Builds (but does not commit) the authored path that results from choosing a candidate.
        private PathEditResult BuildRouteCandidateModel(int fromNodeIndex, int candidateIndex)
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (currentModel == null)
                return PathEditResult.Failed("No editable path is currently loaded.", null);

            ResolvedRouteCandidate candidate = FindRouteCandidate(fromNodeIndex, candidateIndex);
            return candidate == null
                ? PathEditResult.Failed($"No route candidate {candidateIndex} exists for the span starting at node {fromNodeIndex}.", currentModel)
                : PathModelEditor.ApplyRouteCandidate(currentModel, fromNodeIndex, candidate);
        }

        private ResolvedRouteCandidate FindRouteCandidate(int fromNodeIndex, int candidateIndex)
        {
            ResolvedPathSpan span = GetAmbiguousSpans().FirstOrDefault(span => span.FromNodeIndex == fromNodeIndex);
            return span != null && candidateIndex >= 0 && candidateIndex < span.Candidates.Length
                ? span.Candidates[candidateIndex]
                : null;
        }

        public PathEditorCommandResult BeginViaPointPlacementCommand(int afterNodeIndex)
        {
            PathEditResult result = BeginViaPointPlacement(afterNodeIndex);
            return result.Success
                ? PathEditorCommandResult.Succeeded($"Select a track location for the new via point after node {afterNodeIndex}.", currentPathModel)
                : PathEditorCommandResult.FromPathEditResult(result);
        }

        public PathEditorCommandResult BeginViaPointPlacementAtCommand(int afterNodeIndex, PathNode anchor)
        {
            PathEditResult result = BeginViaPointPlacementAt(afterNodeIndex, anchor);
            return result.Success
                ? PathEditorCommandResult.Succeeded($"Via point added after node {afterNodeIndex}; move it or click to confirm.", currentPathModel)
                : PathEditorCommandResult.FromPathEditResult(result);
        }

        public PathEditorCommandResult RemoveViaPointCommand(int nodeIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(RemoveViaPoint(nodeIndex));
        }

        public PathEditorCommandResult SetWaitPointCommand(int nodeIndex, int waitTimeSeconds)
        {
            return PathEditorCommandResult.FromPathEditResult(SetWaitPoint(nodeIndex, waitTimeSeconds));
        }

        public PathEditorCommandResult SetWaitOperationCommand(int nodeIndex, PathNodeWaitInfo operation)
        {
            return PathEditorCommandResult.FromPathEditResult(SetWaitOperation(nodeIndex, operation));
        }

        public PathEditorCommandResult ClearWaitPointCommand(int nodeIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(ClearWaitPoint(nodeIndex));
        }

        public PathEditorCommandResult SetReversalPointCommand(int nodeIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(SetReversalPoint(nodeIndex));
        }

        public PathEditorCommandResult ClearReversalPointCommand(int nodeIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(ClearReversalPoint(nodeIndex));
        }

        // Runs a single-node edit against the current path. Unlike ApplyUndoableEdit this also works when the
        // editor is not yet in edit mode: the current path is promoted to an editable model first, so selecting a
        // node and acting on it does not require a separate 'start editing' step. Keeps the node selected so the
        // user can chain edits on the same node.
        //
        // NOTE: promoting the model must NOT switch the editor into EditMode. EditMode means "interactively
        // appending points to the path tail": it seeds an active path point which the next pointer move turns
        // into a rubber-band segment growing from the last node. That is correct while drawing a path, but after
        // a single-node edit (repair, wait, reversal, via removal) it leaves the path dangling from its end node
        // towards the cursor, which is not what the user asked for.
        private PathEditResult ApplySelectedNodeEdit(int nodeIndex, Func<PathModel, PathEditResult> edit)
        {
            return ApplySelectedNodeEdit(nodeIndex, edit, false);
        }

        private PathEditResult ApplySelectedNodeEdit(int nodeIndex, Func<PathModel, PathEditResult> edit, bool selectChangedNode)
        {
            PathModel currentModel = TryGetEditablePathModel();
            if (HasPendingRouteCandidateInteraction)
                return PendingRouteCandidateEditFailure(currentModel);

            ImmutableArray<PathNode> nodes = currentModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            if (nodeIndex < 0 || nodeIndex >= nodes.Length)
                return PathEditResult.Failed($"Node index {nodeIndex} is out of range.", currentModel);

            PathEditResult result = edit(currentModel);
            if (!result.Success)
                return result;
            if (result.ChangedNodeIndexes.IsEmpty || ReferenceEquals(result.PathModel, currentModel))
                return result;

            if (!EditMode)
            {
                path = currentModel;
                currentPathModel = currentModel;
            }

            PushUndoSnapshot(currentModel);
            unsavedChanges = true;
            RestoreSnapshot(result.PathModel);
            SelectAuthoredNode(selectChangedNode ? result.ChangedNodeIndexes[0] : nodeIndex);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return result;
        }

        public PathEditorCommandResult RepairSelectedNodeCommand(int nodeIndex)
        {
            return PathEditorCommandResult.FromPathEditResult(RepairSelectedNode(nodeIndex));
        }

        public bool BeginMoveNode(int nodeIndex)
        {
            if (!CanMoveNode(nodeIndex))
                return false;

            PathModel currentModel = TryGetEditablePathModel();

            placementSourceEditMode = EditMode;
            placementSourceUnsavedChanges = unsavedChanges;
            if (!EditMode)
            {
                path = currentModel;
                currentPathModel = currentModel;
                RestorePath(currentModel, true);
            }

            placementMode = PathEditorPlacementMode.MoveNode;
            movingNodeIndex = nodeIndex;
            moveSourceModel = currentModel;
            movePreviewModel = null;
            movePreviewAnchor = null;
            movePreviewSpanCommit = null;
            UseStandaloneActivePathPointPreview = true;
            bool initializedPreview = repairMode
                ? InitializeRepairMovePreview()
                : InitializeActivePathPointPreview(nodeIndex);
            if (!initializedPreview)
            {
                ClearMoveNodeState();
                return false;
            }
            SetHiddenPathNodeIndex(nodeIndex);
            SelectAuthoredNode(nodeIndex);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        private bool InitializeRepairMovePreview()
        {
            InitializeStandalonePathPointPreview();
            return true;
        }

        public PathEditorCommandResult BeginMoveNodeCommand(int nodeIndex)
        {
            return BeginMoveNode(nodeIndex)
                ? PathEditorCommandResult.Succeeded($"Select a new track location for node {nodeIndex}.", currentPathModel)
                : PathEditorCommandResult.Failed($"Cannot move path node {nodeIndex}; the node is not available in the current path model.", currentPathModel);
        }

        protected override void OnActivePathPointUpdated()
        {
            if (!stopped && IsPlacementActive)
                UpdateMovePreview();
        }

        private void UpdateMovePreview()
        {
            if (IsPlacingPassingBranchVia)
            {
                TrainPathPointBase viaCandidate = ActivePathPoint;
                if (viaCandidate?.ValidationResult == PathNodeInvalidReasons.None && !viaCandidate.ConnectedSegments.IsDefaultOrEmpty)
                {
                    PathNode viaAnchor = viaCandidate.JunctionNode == null
                        ? CreateReplacementAnchor(viaCandidate)
                        : new PathNode(PointD.ToWorldLocation(viaCandidate.Location))
                        {
                            NodeIndex = viaCandidate.JunctionNode.TrackNodeIndex,
                        };
                    if (EquivalentMoveAnchor(resolvingPreviewAnchor, viaAnchor))
                        return;
                    if (EquivalentMoveAnchor(pendingGuidedPassingBranch?.ViaAnchor, viaAnchor))
                    {
                        CancelInteractivePreview();
                        OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath, PathEditorCommandResult.Succeeded(
                            CatalogManager.Catalog.GetString("Passing-branch via previewed; confirm this via or choose another track location."), currentPathModel)));
                        return;
                    }
                    StartGuidedPassingHover(viaAnchor, viaCandidate.JunctionNode != null);
                }
                else
                {
                    CancelInteractivePreview();
                    OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath, PathEditorCommandResult.Failed(
                        CatalogManager.Catalog.GetString("Choose a track location for the passing-branch via."), currentPathModel)));
                }
                return;
            }
            if (moveSourceModel == null)
            {
                ClearMovePreview();
                return;
            }

            TrainPathPointBase candidate = ActivePathPoint;
            if (candidate == null || candidate.ValidationResult != PathNodeInvalidReasons.None || candidate.ConnectedSegments.IsDefaultOrEmpty)
            {
                // Keep the last valid preview available for Commit Move.
                // off-track (or the pointer may have moved over WPF chrome), but that should not discard the
                // last valid target the user previewed.
                return;
            }

            PathNode replacementAnchor = CreateReplacementAnchor(candidate);
            if (EquivalentMoveAnchor(movePreviewAnchor, replacementAnchor) || EquivalentMoveAnchor(resolvingPreviewAnchor, replacementAnchor))
                return;

            bool isJunction = candidate.JunctionNode != null || candidate.NodeType.Includes(PathNodeType.Junction);
            PathEditResult result = placementMode switch
            {
                PathEditorPlacementMode.MoveNode => MoveSelectedAuthoredNode(moveSourceModel, movingNodeIndex, replacementAnchor, isJunction),
                PathEditorPlacementMode.StartAnchor => PathModelEditor.SetStartAnchor(moveSourceModel, replacementAnchor, isJunction),
                PathEditorPlacementMode.EndAnchor => PathModelEditor.SetEndAnchor(moveSourceModel, replacementAnchor, isJunction),
                PathEditorPlacementMode.BuildRoute => AddRoutePoint(moveSourceModel, replacementAnchor, isJunction),
                _ => PathEditResult.Failed("No path placement is active.", moveSourceModel),
            };
            if (!result.Success)
            {
                // Preserve the last valid preview. A transient invalid hover near overlapping junction geometry
                // must not erase the route point the user can still see and intends to commit.
                return;
            }

            if (repairMode)
            {
                movePreviewAnchor = replacementAnchor;
                movePreviewAuthoringModel = null;
                movePreviewSpanCommit = null;
                movePreviewModel = result.PathModel;
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return;
            }

            bool isPassingInteriorMove = placementMode == PathEditorPlacementMode.MoveNode
                && moveSourceModel.PathNodes.Any(node => node.NextSidingNode >= 0)
                && PathModelEditor.TryGetPassingBranchNodeRole(moveSourceModel, movingNodeIndex, out PassingBranchNodeRole moveRole, out _)
                && moveRole == PassingBranchNodeRole.BranchInterior;
            if (isPassingInteriorMove)
            {
                PathRouteResolution branchResolution = PathRouteResolver.Resolve(result.PathModel, TrackWorld, PathRouteResolverOptions.Default, CancellationToken.None);
                bool passingSpansResolved = branchResolution.IsValid
                    && branchResolution.PassingRoutes.All(route => route.Spans.All(span => span.Status == PathRouteSpanStatus.Resolved));
                if (!passingSpansResolved)
                    return;

                PathPersistenceValidationResult branchMaterialization = PathPersistenceValidationPolicy.MaterializeResolvedPath(result.PathModel, branchResolution, TrackWorld);
                if (!branchMaterialization.PersistenceAllowed)
                    return;

                movePreviewAnchor = replacementAnchor;
                movePreviewAuthoringModel = result.PathModel;
                movePreviewSpanCommit = null;
                movePreviewModel = branchMaterialization.PathModel;
                SetPreviewPath(movePreviewModel);
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return;
            }

            if (interactivePreviewDispatcher == null)
            {
                ApplyResolvedMovePreview(replacementAnchor, result, EvaluateSpanCommit(result.PathModel,
                    result.ChangedNodeIndexes, "Route point preview.", moveSourceModel,
                    AllowsAutomaticReversal(placementMode)));
                return;
            }

            StartInteractivePreview(replacementAnchor, result);
        }

        private void StartGuidedPassingHover(PathNode anchor, bool isJunction)
        {
            CancelInteractivePreview();
            PendingGuidedPassingBranch draft = pendingGuidedPassingBranch;
            if (!OwnsGuidedPassingDraft(draft) || !ReferenceEquals(editorContext.PathEditor, this))
                return;

            CancellationTokenSource cancellation = new CancellationTokenSource();
            interactivePreviewCancellation = cancellation;
            resolvingPreviewAnchor = anchor;
            GuidedPassingHoverCapture capture = new GuidedPassingHoverCapture(draft, ResolveCurrent(draft.SourceModel),
                anchor, isJunction, TrackWorld, placementMode, editorContext.ContentMode, interactivePreviewGeneration);
            // Capture before admission: a queued runner must never recapture or resurrect a later interaction.
            interactivePreviewTask = RunGuidedPassingHoverAsync(capture, cancellation);
            GameWindow.ObserveGameThreadOperation(interactivePreviewTask);
        }

        private async Task RunGuidedPassingHoverAsync(GuidedPassingHoverCapture capture, CancellationTokenSource cancellation)
        {
            CancellationToken token = cancellation.Token;
            try
            {
                await interactivePreviewRunner(() => EvaluateGuidedPassingHoverAsync(capture, cancellation, token)).ConfigureAwait(false);
            }
            finally
            {
                _ = Interlocked.CompareExchange(ref interactivePreviewCancellation, null, cancellation);
                cancellation.Dispose();
            }
        }

        private Task EvaluateGuidedPassingHoverAsync(GuidedPassingHoverCapture capture, CancellationTokenSource cancellation, CancellationToken token)
        {
            return Task.Run(() => EvaluateGuidedPassingVia(capture.SourceModel, capture.SourceResolution,
                capture.StartNodeIndex, capture.RejoinNodeIndex, capture.Anchor, capture.IsJunction,
                capture.World, GuidedPassingOptions, token), token).ContinueWith(async completed =>
                {
                    _ = Interlocked.CompareExchange(ref interactivePreviewCancellation, null, cancellation);
                    if (completed.IsFaulted)
                    {
                        // Observe faults even when logging is disabled or the completion is stale.
                        AggregateException failure = completed.Exception;
                        ILogger logger = Logger;
                        if (logger.IsEnabled(LogLevel.Error))
                            LogPassingBranchPreviewEvaluationFailed(logger, failure.GetBaseException());
                    }
                    Action completion = () => CompleteGuidedPassingHover(capture, completed, token);
                    if (interactivePreviewDispatcher != null)
                        await interactivePreviewDispatcher(completion).ConfigureAwait(false);
                    else
                        await pathLoadCommitDispatcher(() => { completion(); return true; }).ConfigureAwait(false);
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        }

        private void CompleteGuidedPassingHover(GuidedPassingHoverCapture capture, Task<GuidedPassingViaEvaluation> evaluationTask, CancellationToken token)
        {
            PendingGuidedPassingBranch draft = capture.Draft;
            if (token.IsCancellationRequested || evaluationTask.IsCanceled || !OwnsGuidedPassingDraft(draft) || IsSaveInProgress
                || !ReferenceEquals(editorContext.PathEditor, this) || capture.Generation != interactivePreviewGeneration
                || !ReferenceEquals(currentPathModel, capture.SourceModel) || CompositionRevision != capture.SourceRevision
                || !ReferenceEquals(TrackWorld, capture.World) || placementMode != capture.PlacementMode
                || placementMode != PathEditorPlacementMode.PassingBranchVia || editorContext.ContentMode != capture.ContentMode
                || draft.InteractionRevision != capture.InteractionRevision || !ReferenceEquals(draft.TentativeModel, capture.TentativeModel)
                || !ReferenceEquals(draft.Resolution, capture.Resolution) || !EquivalentMoveAnchor(resolvingPreviewAnchor, capture.Anchor))
                return;

            resolvingPreviewAnchor = null;
            PathEditorCommandResult result;
            if (evaluationTask.IsFaulted)
            {
                ILogger logger = Logger;
                if (logger.IsEnabled(LogLevel.Warning))
                    LogPassingBranchPreviewResolutionFailed(logger, evaluationTask.Exception.GetBaseException());
                result = PathEditorCommandResult.Failed(CatalogManager.Catalog.GetString("The passing-branch preview could not be evaluated. Choose another track location to retry."), capture.SourceModel);
            }
            else
            {
                result = ApplyGuidedPassingViaPreview(draft, capture.Anchor, evaluationTask.Result);
            }
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath, result));
        }

        private void StartInteractivePreview(PathNode replacementAnchor, PathEditResult edit)
        {
            if (stopped)
                return;

            interactivePreviewTask = interactivePreviewRunner(() => LaunchInteractivePreview(replacementAnchor, edit));
        }

        private Task LaunchInteractivePreview(PathNode replacementAnchor, PathEditResult edit)
        {
            CancelInteractivePreview();
            CancellationTokenSource cancellation = new CancellationTokenSource();
            interactivePreviewCancellation = cancellation;
            resolvingPreviewAnchor = replacementAnchor;
            int generation = ++interactivePreviewGeneration;
            PathModel sourceModel = moveSourceModel;
            PathEditorPlacementMode sourceMode = placementMode;
            bool allowAutomaticReversal = AllowsAutomaticReversal(sourceMode);

            return Task.Run(() => EvaluateSpanCommit(edit.PathModel, edit.ChangedNodeIndexes,
                "Route point preview.", sourceModel, allowAutomaticReversal, cancellation.Token), cancellation.Token)
                .ContinueWith(async completed =>
                {
                    _ = Interlocked.CompareExchange(ref interactivePreviewCancellation, null, cancellation);
                    if (completed.IsFaulted)
                        _ = completed.Exception;
                    try
                    {
                        await interactivePreviewDispatcher(() => CompleteInteractivePreview(
                            generation, sourceModel, sourceMode, replacementAnchor, edit, completed)).ConfigureAwait(false);
                    }
                    finally
                    {
                        cancellation.Dispose();
                    }
                },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default).Unwrap();
        }

        private void CompleteInteractivePreview(int generation, PathModel sourceModel, PathEditorPlacementMode sourceMode,
            PathNode replacementAnchor, PathEditResult edit, Task<PathSpanCommitResult> resolutionTask)
        {
            if (stopped || generation != interactivePreviewGeneration || !ReferenceEquals(sourceModel, moveSourceModel)
                || sourceMode != placementMode || !EquivalentMoveAnchor(resolvingPreviewAnchor, replacementAnchor))
                return;

            resolvingPreviewAnchor = null;
            if (resolutionTask.IsCanceled)
                return;
            if (resolutionTask.IsFaulted)
            {
                ILogger logger = Logger;
                if (logger.IsEnabled(LogLevel.Warning))
                    LogPathPreviewResolutionFailed(logger, resolutionTask.Exception.GetBaseException());
                return;
            }

            ApplyResolvedMovePreview(replacementAnchor, edit, resolutionTask.Result);
        }

        private void ApplyResolvedMovePreview(PathNode replacementAnchor, PathEditResult edit, PathSpanCommitResult spanCommit)
        {
            if (spanCommit.Status == PathSpanCommitStatus.Unresolved)
                return;

            movePreviewAnchor = replacementAnchor;
            movePreviewAuthoringModel = placementMode == PathEditorPlacementMode.BuildRoute ? edit.PathModel : null;
            movePreviewSpanCommit = spanCommit;
            movePreviewModel = spanCommit.PathModel;
            SetPreviewPath(movePreviewModel);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
        }

        private void CancelInteractivePreview()
        {
            interactivePreviewGeneration++;
            resolvingPreviewAnchor = null;
            CancellationTokenSource cancellation = Interlocked.Exchange(ref interactivePreviewCancellation, null);
            cancellation?.Cancel();
        }

        private static PathEditResult MoveSelectedAuthoredNode(PathModel pathModel, int nodeIndex, PathNode anchor, bool isJunction)
        {
            bool hasPassingBranch = pathModel.PathNodes.Any(node => node.NextSidingNode >= 0);
            if (!hasPassingBranch)
                return PathModelEditor.MoveNode(pathModel, nodeIndex, anchor, isJunction);

            if (!PathModelEditor.TryGetPassingBranchNodeRole(pathModel, nodeIndex, out PassingBranchNodeRole role, out string failure))
                return PathEditResult.Failed(failure, pathModel);

            return role switch
            {
                PassingBranchNodeRole.BranchInterior => PathModelEditor.MovePassingBranchAnchor(pathModel, nodeIndex, anchor, isJunction),
                PassingBranchNodeRole.BranchStart => PathEditResult.Failed("A passing-branch start cannot be moved independently.", pathModel),
                PassingBranchNodeRole.BranchRejoin => PathEditResult.Failed("A passing-branch rejoin cannot be moved independently.", pathModel),
                PassingBranchNodeRole.MainRoute => PathModelEditor.MoveNode(pathModel, nodeIndex, anchor, isJunction),
                _ => PathEditResult.Failed($"Node {nodeIndex} is not part of the supported path topology.", pathModel),
            };
        }

        private void ClearMovePreview()
        {
            CancelInteractivePreview();
            movePreviewAnchor = null;
            movePreviewModel = null;
            movePreviewSpanCommit = null;
            SetPreviewPath(null);
        }

        public bool CancelMoveNode()
            => CancelPlacement();

        public bool CancelPlacement()
        {
            if (pendingGuidedPassingBranch != null)
                return CancelPassingBranchCommand().Success;
            if (!IsPlacementActive && pendingPassingBranchCandidate != null)
            {
                _ = CancelPassingBranchCommand();
                return true;
            }
            if (!IsPlacementActive)
                return false;

            pendingAmbiguousSpanCommit = null;
            ClearPreviewedRouteCandidate();

            int movedNodeIndex = movingNodeIndex;
            PathModel viaSourceModel = pendingViaSourceModel;
            bool viaSourceEditMode = pendingViaSourceEditMode;
            bool viaSourceUnsavedChanges = pendingViaSourceUnsavedChanges;
            bool sourceEditMode = placementSourceEditMode;
            bool sourceUnsavedChanges = placementSourceUnsavedChanges;
            PathModel currentModel = TryGetEditablePathModel();
            bool canceledBuildRoute = IsBuildingRoute;
            ClearMoveNodeState();
            if (canceledBuildRoute)
                routeAuthoringModel = null;
            if (viaSourceModel != null)
            {
                path = viaSourceModel;
                currentPathModel = viaSourceModel;
                RestorePath(viaSourceModel, viaSourceEditMode);
                unsavedChanges = viaSourceUnsavedChanges;
                SelectPathItem(Math.Min(movedNodeIndex, viaSourceModel.PathNodes.Length - 1));
            }
            else if (currentModel != null)
            {
                path = currentModel;
                currentPathModel = currentModel;
                RestorePath(currentModel, sourceEditMode);
                unsavedChanges = sourceUnsavedChanges;
                SelectPathItem(movedNodeIndex >= 0 && movedNodeIndex < currentModel.PathNodes.Length ? movedNodeIndex : -1);
            }

            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        public PathEditorCommandResult CancelMoveNodeCommand()
        {
            return CancelPlacementCommand();
        }

        public PathEditorCommandResult CancelPlacementCommand()
        {
            PathEditorPlacementMode canceledMode = placementMode;
            return CancelPlacement()
                ? PathEditorCommandResult.Succeeded(canceledMode switch
                {
                    PathEditorPlacementMode.StartAnchor => "Start anchor placement canceled.",
                    PathEditorPlacementMode.EndAnchor => "End anchor placement canceled.",
                    PathEditorPlacementMode.BuildRoute => "Current route-point placement canceled; committed points were retained.",
                    _ => "Node move canceled.",
                }, currentPathModel)
                : PathEditorCommandResult.Failed("No path placement is active.", currentPathModel);
        }

        // Direct edits preserve View/Edit mode; an idle loaded path does not require interactive tail extension.
        private PathEditResult ApplyUndoableEdit(Func<PathModel, PathEditResult> edit)
        {
            PathModel currentModel = TryGetEditablePathModel() ?? moveSourceModel;
            if (stopped)
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("Path editing is unavailable after the editor has stopped."), currentModel);
            if (HasPendingRouteCandidateInteraction)
                return PendingRouteCandidateEditFailure(currentModel);
            if (CanCancelPathInteraction)
                return PathEditResult.Failed(CatalogManager.Catalog.GetString("Finish or cancel the active path interaction before editing the path."), currentModel);
            if (currentModel == null)
                return PathEditResult.Failed("No editable path is currently loaded.", null);

            PathEditResult result = edit(currentModel);
            if (!result.Success)
                return result;

            PushUndoSnapshot(currentModel);
            RestoreSnapshot(result.PathModel);
            unsavedChanges = true;
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return result;
        }

        private static PathEditResult PendingRouteCandidateEditFailure(PathModel currentModel)
        {
            return PathEditResult.Failed(CatalogManager.Catalog.GetString("Accept or cancel the pending route candidate before editing the path."), currentModel);
        }

        private bool HasNodeType(Func<PathModel, bool> predicate)
        {
            if (stopped || IsSaveInProgress || CanCancelPathInteraction)
                return false;

            PathModel currentModel = TryGetEditablePathModel();
            return currentModel != null && predicate(currentModel);
        }

        private static bool HasFlag(PathModel pathModel, PathNodeType nodeType)
        {
            foreach (PathNode node in pathModel.PathNodes)
            {
                if ((node.NodeType & nodeType) == nodeType)
                    return true;
            }
            return false;
        }

        // Re-snaps the model to the current track and rebuilds its route, weaving any resolved passing branches
        // back into the generated graph. This is the whole-path "fix broken path" operation: each node is
        // re-anchored via its hybrid anchor (stored track node index first, stored location when that index no
        // longer matches the layout, see PathRouteResolver.ResolveTrackNodeIndex), so a path stays usable after
        // the underlying track database changed. On resolver/generation failure (including passing shapes the
        // generator cannot represent, such as non-rejoining branches) the original model is returned unchanged
        // with the reason.
        internal static PathEditResult SnapPathToTrack(PathModel model, TrackWorld trackWorld)
        {
            PathGenerationResult generation = GenerateTrackSnappedPath(model, trackWorld);
            return generation.Success
                ? PathEditResult.Succeeded(generation.Message, generation.PathModel, generation.ChangedNodeIndexes)
                : PathEditResult.Failed(generation.Message, model);
        }

        // Resolves and rebuilds the model using the same materialization policy as normal persistence, including
        // deterministic tie-breaking for warning-only ambiguous spans. Shared by SnapToTrack and snap-on-save.
        internal static PathGenerationResult GenerateTrackSnappedPath(PathModel model, TrackWorld trackWorld)
        {
            PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.ResolveAndMaterialize(model, trackWorld);
            return materialization.PersistenceAllowed
                ? PathGenerationResult.Succeeded("Path generated.", materialization.PathModel, materialization.Diagnostics, materialization.ChangedNodeIndexes)
                : PathGenerationResult.Failed(materialization.FailureMessage, model, materialization.Diagnostics);
        }
        #endregion

        internal TransientPathDraft CaptureTransientDraft(PathModel model) => new TransientPathDraft(model, openedImport);

        internal bool CanUpdateSource(PathModel model, long revision) => model != null && !model.Imported && !stopped && !HasUnsavedChanges && !IsSaveInProgress &&
            !CanCancelPathInteraction && ReferenceEquals(currentPathModel, model) && CompositionRevision == revision;

        internal PathSaveOperation BeginSourceUpdate(PathSourceUpdate preview, CancellationToken cancellationToken)
        {
            if (!CanUpdateSource(preview.EditorModel, preview.EditorRevision))
                return null;

            PathModel sourceModel = currentPathModel;
            PathSaveOperation operation = new PathSaveOperation(true, sourceModel, sourceModel.Id, PersistSourceUpdate(preview, cancellationToken));
            activeSaveOperation = operation;
            return operation;
        }

        private async Task<PathPersistenceValidationResult> PersistSourceUpdate(PathSourceUpdate preview, CancellationToken cancellationToken)
        {
            PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ValidateForPersistence(preview.Candidate, TrackWorld);
            if (!validation.PersistenceAllowed)
                return validation;

            PathModel candidate = await PathSourceBaseline.AttachRevisionAsync(preview.UpdatesTraversal ? validation.PathModel : preview.Candidate,
                preview.IncomingBytes, routeData, cancellationToken).ConfigureAwait(false);
            PathSourceUpdate latest = await PathSourceUpdate.PreviewAsync(preview.EditorModel, preview.EditorRevision, preview.Route, preview.RouteVersion,
                TrackWorld, cancellationToken).ConfigureAwait(false);
            if (latest.Candidate == null || !string.Equals(latest.NativeDigest, preview.NativeDigest, StringComparison.Ordinal) ||
                !string.Equals(latest.IncomingDigest, preview.IncomingDigest, StringComparison.Ordinal))
                return new PathPersistenceValidationResult(false, preview.EditorModel, null, default, default,
                    CatalogManager.Catalog.GetString("The saved path or source changed. Review the source update again."), null);

            Task<PathModel> publication = null;
            bool admitted = await pathLoadCommitDispatcher(() =>
            {
                if (stopped || HasUnsavedChanges || CanCancelPathInteraction || CompositionRevision != preview.EditorRevision ||
                    !ReferenceEquals(currentPathModel, preview.EditorModel))
                    return false;
                publication = routeData.Save(candidate with { Imported = false, ValidationState = ResolveValidationState(validation.Resolution) }, cancellationToken);
                return true;
            }).ConfigureAwait(false);
            if (!admitted)
                return new PathPersistenceValidationResult(false, preview.EditorModel, null, default, default,
                    CatalogManager.Catalog.GetString("The active route or path changed. Review the source update again."), null);

            PathModel saved = await publication.ConfigureAwait(false);
            return new PathPersistenceValidationResult(true, saved, validation.Resolution, validation.Diagnostics, validation.ChangedNodeIndexes, null, null);
        }

        internal PathSaveOperation BeginSave(PathModelHeader pathDetails)
        {
            ArgumentNullException.ThrowIfNull(pathDetails);

            if (CanCancelPathInteraction)
                return new PathSaveOperation(false, currentPathModel, currentPathModel?.Id, Task.FromResult(ActiveInteractionSaveFailure()));

            if (activeSaveOperation != null)
            {
                return new PathSaveOperation(false, currentPathModel, currentPathModel?.Id, Task.FromResult(new PathPersistenceValidationResult(false,
                    currentPathModel, null, default, default, "A save is already in progress for this path.", null)));
            }

            PathModel sourceModel = currentPathModel;
            PathModel pathModel = new PathModel(pathDetails)
            {
                Imported = false,
                PathNodes = sourceModel?.PathNodes ?? ImmutableArray<PathNode>.Empty,
                Tags = sourceModel != null ? sourceModel.Tags : pathDetails.Tags,
            };
            PathSaveOperation operation = new PathSaveOperation(true, sourceModel, sourceModel?.Id,
                SaveValidatedPath(pathModel, routeData, TrackWorld, openedImport, CancellationToken.None));
            activeSaveOperation = operation;
            return operation;
        }

        /// <summary>
        /// Completes the current save on the game thread. A save result only replaces the editor model when the
        /// captured source is still current; mutations committed while I/O was pending remain dirty.
        /// </summary>
        internal bool CompleteSave(PathSaveOperation operation, PathPersistenceValidationResult validation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            ArgumentNullException.ThrowIfNull(validation);

            if (!ReferenceEquals(activeSaveOperation, operation))
                return false;

            activeSaveOperation = null;

            if (!validation.PersistenceAllowed)
                return true;

            if (!ReferenceEquals(currentPathModel, operation.SourceModel))
                return true;

            path = validation.PathModel;
            currentPathModel = validation.PathModel;
            unsavedChanges = false;
            if (operation.SourceModel?.Imported == false && !string.Equals(operation.SourceModel.Tags?.GetValueOrDefault(PathSourceBaseline.Tag),
                validation.PathModel.Tags?.GetValueOrDefault(PathSourceBaseline.Tag), StringComparison.Ordinal))
                ClearHistory();
            RestorePath(validation.PathModel, false);

            OnPathChanged?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return true;
        }

        /// <summary>Clears the pending save after a persistence failure on the game thread.</summary>
        internal bool CancelSave(PathSaveOperation operation)
        {
            ArgumentNullException.ThrowIfNull(operation);

            if (!ReferenceEquals(activeSaveOperation, operation))
                return false;

            activeSaveOperation = null;
            return true;
        }

        internal PathPersistenceValidationResult ValidateCurrentPathForPersistence()
        {
            if (CanCancelPathInteraction)
                return ActiveInteractionSaveFailure();
            PathModel pathModel = TryGetEditablePathModel();
            if (pathModel == null)
            {
                return new PathPersistenceValidationResult(false, null, null, default, default,
                    "No editable path is currently loaded.", null);
            }

            return PathPersistenceValidationPolicy.ValidateForPersistence(pathModel, ResolveCurrent(pathModel), TrackWorld);
        }

        private PathPersistenceValidationResult ActiveInteractionSaveFailure()
        {
            return new PathPersistenceValidationResult(false, currentPathModel, null, default, default,
                CatalogManager.Catalog.GetString("Finish or cancel the active path interaction before saving."), null);
        }

        internal static Task<PathPersistenceValidationResult> SaveValidatedPath(PathModel pathModel, RouteModel routeData, TrackWorld trackWorld, CancellationToken cancellationToken) =>
            SaveValidatedPath(pathModel, routeData, trackWorld, null, cancellationToken);

        private static async Task<PathPersistenceValidationResult> SaveValidatedPath(PathModel pathModel, RouteModel routeData, TrackWorld trackWorld,
            PathModel openedImport, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(pathModel);
            ArgumentNullException.ThrowIfNull(routeData);

            PathPersistenceValidationResult validation = PathPersistenceValidationPolicy.ValidateForPersistence(pathModel, trackWorld);
            if (!validation.PersistenceAllowed)
                return validation;

            PathModel validatedModel = validation.PathModel with { Imported = false, ValidationState = ResolveValidationState(validation.Resolution) };
            validatedModel = await PathSourceBaseline.AttachAsync(validatedModel, openedImport, routeData, cancellationToken).ConfigureAwait(false);
            PathModel savedModel = await routeData.Save(validatedModel, cancellationToken).ConfigureAwait(false);
            return new PathPersistenceValidationResult(true, savedModel, validation.Resolution, validation.Diagnostics, validation.ChangedNodeIndexes, null, null);
        }

        /// <summary>
        /// Validates the paths of <paramref name="routeModel"/> against <paramref name="trackWorld"/> and persists
        /// the resulting <see cref="PathModelHeader.ValidationState"/>. When <paramref name="forceRevalidate"/> is
        /// <see langword="false"/> only paths that have never been validated
        /// (<see cref="PathValidationState.NotValidated"/>) are resolved, which keeps the common route-open case
        /// cheap; when <see langword="true"/> every path is re-resolved (used by the explicit "validate all paths"
        /// command and after a route may have changed). Each path is persisted only when its computed state differs
        /// from the stored value. Returns the number of paths found to be invalid.
        /// </summary>
        internal static async Task<int> ValidateRoutePaths(RouteModelHeader routeModel, TrackWorld trackWorld, bool forceRevalidate, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(routeModel);

            ImmutableArray<PathModelHeader> headers = await routeModel.GetRoutePaths(cancellationToken).ConfigureAwait(false);
            int invalidCount = 0;
            int revalidatedCount = 0;

            foreach (PathModelHeader header in headers)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!forceRevalidate && header.ValidationState != PathValidationState.NotValidated)
                {
                    if (header.ValidationState == PathValidationState.Invalid)
                        invalidCount++;
                    continue;
                }

                PathModel pathModel = await header.GetExtended(cancellationToken).ConfigureAwait(false);
                if (pathModel == null)
                    continue;

                PathValidationState state = ResolveValidationState(pathModel, trackWorld);
                if (state == PathValidationState.Invalid)
                    invalidCount++;

                if (pathModel.ValidationState != state)
                {
                    _ = await routeModel.Save(pathModel with { ValidationState = state }, cancellationToken).ConfigureAwait(false);
                    revalidatedCount++;
                }
            }

            if (revalidatedCount > 0)
                LogPathsRevalidated(Logger, revalidatedCount, routeModel.Id, invalidCount);

            return invalidCount;
        }

        private void MousePressedLeft(UserCommandArgs userCommandArgs, Microsoft.Xna.Framework.GameTime gameTime, KeyModifiers keyModifiers)
        {
            if (stopped)
                return;
            editorDragged = false;
        }

        public void MouseDragged(UserCommandArgs userCommandArgs, KeyModifiers keyModifiers)
        {
            if (stopped)
                return;
            editorDragged = true;
        }

        public void MouseReleasedLeft(UserCommandArgs userCommandArgs, KeyModifiers keyModifiers)
        {
            if (stopped)
                return;
            if (IsPlacementActive)
            {
                // Commit only on a genuine click; a drag is a map pan and must not drop the anchor at the
                // drag-release location (mirrors the pointerDraggedSinceLeftPress guard in GameWindow.UserActivity).
                if (!editorDragged)
                {
                    long clickTick = Environment.TickCount64;
                    if (IsBuildingRoute && clickTick - lastRoutePointClickTick <= DoubleClickIntervalMilliseconds)
                    {
                        PathEditorCommandResult result = FinishPathCommand();
                        if (!result.Success)
                            LogPathFinishFailed(Logger, result.Message);
                        lastRoutePointClickTick = 0;
                    }
                    else
                    {
                        PathEditResult result = CommitPlacement();
                        if (!result.Success)
                            LogMovedPathNodeCommitFailed(Logger, result.Message);
                        else if (IsBuildingRoute)
                            lastRoutePointClickTick = clickTick;
                    }
                    userCommandArgs.Handled = true;
                }
                editorDragged = false;
                return;
            }

            editorDragged = false;
        }

        private void ClearHistory()
        {
            undoHistory.Clear();
            redoHistory.Clear();
        }

        public PathEditResult CommitMoveNode()
            => CommitPlacement();

        public PathEditResult CommitPlacement() => CommitPlacement(true);

        private PathEditResult CommitPlacement(bool continueRouteBuilding)
        {
            if (IsPlacingPassingBranchVia)
                return ConfirmPassingBranchVia();
            PathModel currentModel = TryGetEditablePathModel() ?? moveSourceModel;
            if (stopped)
                return PathEditResult.Failed("No path placement is active.", currentModel);
            if (currentModel == null)
                return PathEditResult.Failed("No editable path is currently loaded.", null);
            if (!IsPlacementActive)
                return PathEditResult.Failed("No path placement is active.", currentModel);
            if (HasPendingRouteCandidateInteraction)
                return PendingRouteCandidateEditFailure(currentModel);

            PathModel committedModel = movePreviewModel;
            PathModel committedAuthoringModel = movePreviewAuthoringModel;
            PathEditResult result = null;
            if (committedModel == null)
            {
                TrainPathPointBase candidate = ActivePathPoint;
                if (candidate == null || candidate.ValidationResult != PathNodeInvalidReasons.None || candidate.ConnectedSegments.IsDefaultOrEmpty)
                    return PathEditResult.Failed("Select a valid track location for the node.", currentModel);

                PathNode replacementAnchor = CreateReplacementAnchor(candidate);
                bool isJunction = candidate.JunctionNode != null || candidate.NodeType.Includes(PathNodeType.Junction);
                result = placementMode switch
                {
                    PathEditorPlacementMode.MoveNode => PathModelEditor.MoveNode(currentModel, movingNodeIndex, replacementAnchor, isJunction),
                    PathEditorPlacementMode.StartAnchor => PathModelEditor.SetStartAnchor(currentModel, replacementAnchor, isJunction),
                    PathEditorPlacementMode.EndAnchor => PathModelEditor.SetEndAnchor(currentModel, replacementAnchor, isJunction),
                    PathEditorPlacementMode.BuildRoute => AddRoutePoint(currentModel, replacementAnchor, isJunction),
                    _ => PathEditResult.Failed("No path placement is active.", currentModel),
                };
                if (!result.Success)
                    return result;

                committedAuthoringModel = result.PathModel;
                if (placementMode == PathEditorPlacementMode.MoveNode && currentModel.PathNodes.Any(node => node.NextSidingNode >= 0))
                {
                    result = MoveSelectedAuthoredNode(currentModel, movingNodeIndex, replacementAnchor, isJunction);
                    if (!result.Success)
                        return result;

                    PathRouteResolution resolution = PathRouteResolver.Resolve(result.PathModel, TrackWorld, PathRouteResolverOptions.Default, CancellationToken.None);
                    if (!resolution.IsValid)
                        return PathEditResult.Failed("The moved path node leaves the main or passing route unresolved.", currentModel);

                    PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.MaterializeResolvedPath(result.PathModel, resolution, TrackWorld);
                    if (!materialization.PersistenceAllowed)
                        return PathEditResult.Failed(materialization.FailureMessage, currentModel);

                    result = PathEditResult.Succeeded(result.Message, materialization.PathModel, materialization.ChangedNodeIndexes);
                }

                committedModel = result.PathModel;
                if (placementMode == PathEditorPlacementMode.BuildRoute)
                    committedAuthoringModel = result.PathModel;
            }

            PathEditorPlacementMode committedMode = placementMode;
            int movedNodeIndex = movingNodeIndex;
            PathModel undoSnapshot = pendingViaSourceModel ?? currentModel;

            if (repairMode)
            {
                PushUndoSnapshot(undoSnapshot);
                unsavedChanges = true;
                ClearMoveNodeState();
                RestoreSnapshot(committedModel);
                OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
                return PathEditResult.Succeeded($"Moved node {movedNodeIndex}.", currentPathModel, ImmutableArray.Create(movedNodeIndex));
            }

            // Every placement commit funnels through the unified span-commit routine, so the affected span is
            // resolved and materialized exactly like a directly authored anchor.
            ImmutableArray<int> changedNodeIndexes = result?.ChangedNodeIndexes ?? ImmutableArray.Create(movedNodeIndex);
            bool isPassingBranchMove = committedMode == PathEditorPlacementMode.MoveNode
                && PathModelEditor.TryGetPassingBranchNodeRole(undoSnapshot, movedNodeIndex, out PassingBranchNodeRole moveRole, out _)
                && moveRole == PassingBranchNodeRole.BranchInterior
                && movePreviewSpanCommit == null;
            PathSpanCommitResult spanCommit = isPassingBranchMove
                ? PathSpanCommitResult.Resolved("Passing-branch move committed.", committedModel, changedNodeIndexes)
                : movePreviewSpanCommit ?? EvaluateSpanCommit(committedModel, changedNodeIndexes, "Placement committed.", undoSnapshot,
                    AllowsAutomaticReversal(placementMode));
            if (spanCommit.Status == PathSpanCommitStatus.Unresolved)
                return PathEditResult.Failed(spanCommit.Message, currentModel);
            if (spanCommit.Status == PathSpanCommitStatus.Ambiguous)
            {
                BeginPendingAmbiguousSpanCommit(undoSnapshot, spanCommit,
                    committedMode == PathEditorPlacementMode.BuildRoute && continueRouteBuilding);
                return PathEditResult.Failed(spanCommit.Message, currentModel);
            }
            if (spanCommit.Status == PathSpanCommitStatus.Resolved)
                committedModel = spanCommit.PathModel;

            if (isPassingBranchMove)
            {
                PathPersistenceValidationResult materialization = PathPersistenceValidationPolicy.ResolveAndMaterialize(committedAuthoringModel, TrackWorld);
                if (!materialization.PersistenceAllowed)
                    return PathEditResult.Failed(materialization.FailureMessage, currentModel);
                PathRouteDiagnostic eventDiagnostic = FindNewSimulatorEventDiagnostic(undoSnapshot, committedAuthoringModel,
                    materialization, ImmutableArray.Create(movedNodeIndex));
                if (eventDiagnostic != null)
                    return PathEditResult.Failed(PathPersistenceValidationPolicy.DiagnosticMessage(eventDiagnostic), currentModel);
            }

            bool movedStartOrEnd = committedMode == PathEditorPlacementMode.MoveNode
                && movedNodeIndex >= 0 && movedNodeIndex < undoSnapshot.PathNodes.Length
                && (undoSnapshot.PathNodes[movedNodeIndex].NodeType.Includes(PathNodeType.Start)
                    || undoSnapshot.PathNodes[movedNodeIndex].NodeType.Includes(PathNodeType.End));
            if (committedMode is PathEditorPlacementMode.StartAnchor or PathEditorPlacementMode.EndAnchor
                or PathEditorPlacementMode.BuildRoute || movedStartOrEnd)
                committedModel = ApplyEndpointMetadata(committedModel, committedMode, movedNodeIndex);

            bool beginRouteBuilding = committedMode == PathEditorPlacementMode.StartAnchor
                && !HasFlag(undoSnapshot, PathNodeType.Start);
            PushUndoSnapshot(undoSnapshot);
            unsavedChanges = true;
            ClearMoveNodeState();
            path = committedModel;
            currentPathModel = committedModel;
            if (committedMode == PathEditorPlacementMode.BuildRoute)
                routeAuthoringModel = committedAuthoringModel;
            RestorePath(committedModel, false);
            PathEditResult committedResult = committedMode switch
            {
                PathEditorPlacementMode.StartAnchor => PathEditResult.Succeeded("Start anchor placed.", committedModel, result?.ChangedNodeIndexes ?? ImmutableArray.Create(movedNodeIndex)),
                PathEditorPlacementMode.EndAnchor => PathEditResult.Succeeded("End anchor placed.", committedModel, result?.ChangedNodeIndexes ?? ImmutableArray.Create(movedNodeIndex)),
                PathEditorPlacementMode.BuildRoute => PathEditResult.Succeeded("Route point added.", committedModel, spanCommit.ChangedNodeIndexes),
                _ => PathEditResult.Succeeded($"Moved node {movedNodeIndex}.", committedModel, ImmutableArray.Create(movedNodeIndex)),
            };
            int selectedIndex = committedMode == PathEditorPlacementMode.StartAnchor
                ? IndexOfNodeType(committedModel, PathNodeType.Start, 0)
                : committedMode == PathEditorPlacementMode.EndAnchor
                    ? IndexOfNodeType(committedModel, PathNodeType.End, committedModel.PathNodes.Length - 1)
                    : movedNodeIndex;
            SelectPathItem(selectedIndex);
            if (committedMode is PathEditorPlacementMode.StartAnchor or PathEditorPlacementMode.EndAnchor)
            {
                PathGenerationResult generated = GenerateTrackSnappedPath(committedModel, TrackWorld);
                if (generated.Success)
                    SetPreviewPath(generated.PathModel);
            }
            if (beginRouteBuilding)
                _ = BeginAnchorPlacement(PathEditorPlacementMode.BuildRoute);
            else if (committedMode == PathEditorPlacementMode.BuildRoute && continueRouteBuilding)
                _ = BeginAnchorPlacement(PathEditorPlacementMode.BuildRoute);
            OnPathUpdated?.Invoke(this, new PathEditorChangedEventArgs(TrainPath));
            return committedResult;
        }

        private PathModel ApplyEndpointMetadata(PathModel pathModel, PathEditorPlacementMode committedMode, int movedNodeIndex)
        {
            PathRouteResolution resolution = PathRouteResolver.Resolve(pathModel, TrackWorld,
                PathRouteResolverOptions.Default, CancellationToken.None);
            bool updateStart = committedMode is PathEditorPlacementMode.StartAnchor or PathEditorPlacementMode.BuildRoute
                || committedMode == PathEditorPlacementMode.MoveNode && movedNodeIndex >= 0
                && movedNodeIndex < pathModel.PathNodes.Length
                && pathModel.PathNodes[movedNodeIndex].NodeType.Includes(PathNodeType.Start);
            bool updateEnd = committedMode is PathEditorPlacementMode.EndAnchor or PathEditorPlacementMode.BuildRoute
                || committedMode == PathEditorPlacementMode.MoveNode && movedNodeIndex >= 0
                && movedNodeIndex < pathModel.PathNodes.Length
                && pathModel.PathNodes[movedNodeIndex].NodeType.Includes(PathNodeType.End);

            return pathModel with
            {
                Start = updateStart
                    ? PathEndpointNameResolver.Resolve(pathModel, resolution, TrackWorld, true,
                        PathEndpointNameResolver.DefaultMaximumDistance)
                    : pathModel.Start,
                End = updateEnd
                    ? PathEndpointNameResolver.Resolve(pathModel, resolution, TrackWorld, false,
                        PathEndpointNameResolver.DefaultMaximumDistance)
                    : pathModel.End,
            };
        }

        // Only the endpoint-authoring modes advance the route forward, so only they can meaningfully interpret a
        // backwards click as a reversal. Moving an existing node keeps rejecting, because a reversal there would
        // silently change the meaning of a node the user only intended to reposition.
        private static bool AllowsAutomaticReversal(PathEditorPlacementMode mode)
            => mode is PathEditorPlacementMode.BuildRoute or PathEditorPlacementMode.EndAnchor;

        private static PathEditResult AddRoutePoint(PathModel pathModel, PathNode anchor, bool isJunction)
        {
            if (!HasFlag(pathModel, PathNodeType.End))
                return PathModelEditor.SetEndAnchor(pathModel, anchor, isJunction);

            PathEditResult removeEnd = PathModelEditor.RemoveEnd(pathModel);
            if (!removeEnd.Success)
                return removeEnd;

            return PathModelEditor.SetEndAnchor(removeEnd.PathModel, anchor, isJunction);
        }

        public PathEditorCommandResult CommitMoveNodeCommand()
        {
            return PathEditorCommandResult.FromPathEditResult(CommitPlacement());
        }

        public PathEditorCommandResult CommitPlacementCommand()
            => PathEditorCommandResult.FromPathEditResult(CommitPlacement());

        private static PathNode CreateReplacementAnchor(TrainPathPointBase candidate)
        {
            int trackNodeIndex = !candidate.ConnectedSegments.IsDefaultOrEmpty
                ? candidate.ConnectedSegments[0].TrackNodeIndex
                : candidate.NearestTrackDistance?.TrackNodeIndex ?? candidate.NodeIndex;

            return new PathNode(PointD.ToWorldLocation(candidate.Location))
            {
                NodeIndex = trackNodeIndex,
            };
        }

        internal static bool EquivalentMoveAnchor(PathNode first, PathNode second)
        {
            return ReferenceEquals(first, second) || first != null && second != null && first.NodeIndex == second.NodeIndex && first.Location == second.Location;
        }

        private void ClearMoveNodeState()
        {
            placementMode = PathEditorPlacementMode.None;
            movingNodeIndex = -1;
            pendingViaNodeIndex = -1;
            pendingViaSourceModel = null;
            pendingViaSourceEditMode = false;
            pendingViaSourceUnsavedChanges = false;
            placementSourceEditMode = false;
            placementSourceUnsavedChanges = false;
            moveSourceModel = null;
            movePreviewAuthoringModel = null;
            lastRoutePointClickTick = 0;
            ClearMovePreview();
            UseStandaloneActivePathPointPreview = false;
            SetHiddenPathNodeIndex(-1);
        }

        private void ClearPassingBranchRejoinSelection()
        {
            pendingPassingBranchStartNodeIndex = -1;
            pendingPassingBranchSourceModel = null;
            passingBranchInteractionRevision++;
        }

        private void ClearTransientPathInteractionState()
        {
            ClearPathCombinationPreview();
            RestoreGuidedPassingPlacementInput();
            ClearMoveNodeState();
            routeAuthoringModel = null;
            pendingAmbiguousSpanCommit = null;
            ClearPassingBranchRejoinSelection();
            pendingPassingBranchCandidate = null;
            pendingGuidedPassingBranch = null;
            ClearPreviewedRouteCandidate();
            editorDragged = false;
        }

        private void RestorePendingViaSource()
        {
            PathModel sourceModel = pendingViaSourceModel;
            bool sourceEditMode = pendingViaSourceEditMode;
            bool sourceUnsavedChanges = pendingViaSourceUnsavedChanges;
            ClearMoveNodeState();
            if (sourceModel == null)
                return;

            path = sourceModel;
            currentPathModel = sourceModel;
            RestorePath(sourceModel, sourceEditMode);
            unsavedChanges = sourceUnsavedChanges;
        }

        private PathModel TryCaptureSnapshot()
        {
            try
            {
                // Interactive point add/remove captures the model directly instead of going through
                // RestoreSnapshot, so refresh the validation state here as well.
                return TrainPath == null || path == null ? null : RefreshValidationState(ConvertTrainPath(path));
            }
            catch (InvalidOperationException ex)
            {
                ILogger logger = Logger;
                if (logger.IsEnabled(LogLevel.Warning))
                    LogUndoSnapshotCaptureFailed(logger, BuildSnapshotContext(), ex);
                return null;
            }
        }

        private PathModel TryGetEditablePathModel()
        {
            return currentPathModel;
        }

        internal PathModel TryCaptureCurrentPathModel()
        {
            return TryGetEditablePathModel();
        }

        private void ClearAuthoredNodeSelection()
        {
            selectedAuthoredNode = null;
            selectedAuthoredNodeIndex = -1;
        }

        private void ReconcileAuthoredNodeSelection(PathModel snapshot)
        {
            ImmutableArray<PathNode> nodes = snapshot?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            if (nodes.IsEmpty)
            {
                ClearAuthoredNodeSelection();
                return;
            }

            int selectedIndex = -1;
            if (selectedAuthoredNode != null)
            {
                for (int i = 0; i < nodes.Length; i++)
                {
                    if (ReferenceEquals(nodes[i], selectedAuthoredNode))
                    {
                        selectedIndex = i;
                        break;
                    }
                }
            }

            if (selectedIndex < 0 && selectedAuthoredNodeIndex >= 0)
                selectedIndex = Math.Min(selectedAuthoredNodeIndex, nodes.Length - 1);

            if (selectedIndex < 0)
                return;

            selectedAuthoredNodeIndex = selectedIndex;
            selectedAuthoredNode = nodes[selectedIndex];
            if (!repairMode)
                SelectPathItem(selectedIndex);
        }

        private static int IndexOfNodeType(PathModel pathModel, PathNodeType nodeType, int fallback)
        {
            ImmutableArray<PathNode> nodes = pathModel?.PathNodes ?? ImmutableArray<PathNode>.Empty;
            for (int i = 0; i < nodes.Length; i++)
            {
                if (nodes[i].NodeType.Includes(nodeType))
                    return i;
            }
            return fallback;
        }

        private string BuildSnapshotContext()
        {
            return BuildSnapshotContext(path, TrainPath, EditMode, CanUndo, CanRedo, editorDragged);
        }

        internal static string BuildSnapshotContext(PathModelHeader path, TrainPathBase trainPath, bool editMode, bool canUndo, bool canRedo, bool editorDragged)
        {
            int pointCount = trainPath?.PathPoints.Count ?? 0;
            string invalidPoints = trainPath == null
                ? "none"
                : string.Join(", ", trainPath.PathPoints
                    .Select((point, index) => new { Point = point, Index = index })
                    .Where(item => item.Point.ValidationResult != PathNodeInvalidReasons.None || item.Point.ConnectedSegments.IsDefaultOrEmpty)
                    .Take(5)
                    .Select(item => $"#{item.Index}:{item.Point.NodeType}:{FormatInvalidPointState(item.Point)}"));

            if (string.IsNullOrEmpty(invalidPoints))
                invalidPoints = "none";

            return $"PathId='{path?.Id ?? "<none>"}', PathName='{path?.Name ?? "<none>"}', EditMode={editMode}, "
                + $"PointCount={pointCount}, InvalidPoints={invalidPoints}, CanUndo={canUndo}, CanRedo={canRedo}, "
                + $"EditorDragged={editorDragged}";
        }

        private static string FormatInvalidPointState(TrainPathPointBase point)
        {
            string validation = point.ValidationResult == PathNodeInvalidReasons.None ? "None" : point.ValidationResult.ToString();
            string connectedSegments = point.ConnectedSegments.IsDefault
                ? "DefaultSegments"
                : $"Segments={point.ConnectedSegments.Length}";

            return $"{validation}/{connectedSegments}";
        }

        private void PushUndoSnapshot(PathModel snapshot)
        {
            if (snapshot == null)
                return;

            undoHistory.Push(snapshot);
            redoHistory.Clear();
            ++editRevision;
        }

        private void RestoreSnapshot(PathModel snapshot)
        {
            ArgumentNullException.ThrowIfNull(snapshot);
            ++editRevision;

            // Every mutation funnels through here, so this is where the model's validation state is refreshed.
            snapshot = RefreshValidationState(NormalizeEditorPathModel(snapshot));

            // Preserve the current View/Edit mode across the rebuild: undoing/redoing or mutating must not
            // silently switch a path that was opened for viewing into edit mode.
            path = snapshot;
            currentPathModel = snapshot;
            repairMode = ResolveCurrent(snapshot)?.HighestSeverity == PathRouteDiagnosticSeverity.Fatal;
            if (repairMode)
                ClearRuntimePathState(true);
            else
                RestorePath(snapshot, EditMode);
            ReconcileAuthoredNodeSelection(snapshot);
            ClearMoveNodeState();
            editorDragged = false;
        }

        // Repair-mode consumers require initialized nodes, even when persisted content has no node array.
        private static PathModel NormalizeEditorPathModel(PathModel pathModel)
        {
            return pathModel?.PathNodes.IsDefault == true
                ? pathModel with { PathNodes = ImmutableArray<PathNode>.Empty }
                : pathModel;
        }

        // Recomputes the model's persisted ValidationState. ValidationState travels with the model, so an edit
        // that replaces PathNodes would otherwise keep the previously persisted value and leave the path list and
        // details showing a stale valid/invalid marker until the path is saved or 'Validate All' is run.
        internal static PathModel RefreshValidationState(PathModel pathModel, TrackWorld trackWorld)
        {
            if (pathModel == null)
                return null;

            return ApplyValidationState(pathModel, ResolveValidationState(pathModel, trackWorld));
        }

        // Instance variant reusing the editor's resolution cache, so the resolution computed here is the same one
        // consumers get from ResolveCurrent.
        private PathModel RefreshValidationState(PathModel pathModel)
        {
            PathRouteResolution resolution = ResolveCurrent(pathModel);
            return resolution == null ? pathModel : ApplyValidationState(pathModel, ResolveValidationState(resolution));
        }

        private static PathModel ApplyValidationState(PathModel pathModel, PathValidationState validationState)
        {
            return validationState == pathModel.ValidationState ? pathModel : pathModel with { ValidationState = validationState };
        }
    }
}
