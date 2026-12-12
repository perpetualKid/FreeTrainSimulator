using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.ToolWindows;

using GetText;

namespace FreeTrainSimulator.Toolbox.ViewModels
{
    /// <summary>
    /// Bindable view model for the hosted train-path dockable tool window. Pulls an immutable
    /// <see cref="TrainPathSnapshot"/> from the <see cref="TrainPathToolWindow"/> bridge on the shared
    /// <see cref="ToolWindowRefreshScheduler"/> and exposes three views (available paths, the selected path's
    /// nodes, and its metadata). Path selection and node highlight are forwarded back to the bridge (which
    /// marshals them onto the game thread).
    /// </summary>
    internal sealed class TrainPathToolWindowViewModel : PollingToolWindowViewModel
    {
        private readonly TrainPathToolWindow toolWindow;
        private string searchText = string.Empty;
        private bool isPathFilterRowVisible;
        private string statusMessage = string.Empty;
        private bool statusMessageIsWarning;
        private TrainPathListItemViewModel selectedPath;
        private TrainPathNodeItemViewModel selectedNode;
        private TrainPathRouteCandidateItemViewModel selectedRouteCandidate;
        private TrainPathDiagnosticItemViewModel selectedDiagnostic;
        private int selectedTabIndex;
        private string snapshotSelectedPathId;
        private bool canUndo;
        private bool canRedo;
        private bool canSnapToTrack;
        private bool canReversePath;
        private bool canCombineSelectedPaths;
        private bool isCombiningPaths;
        private bool canCreatePath;
        private bool canValidatePaths;
        private bool canSavePath;
        private bool canCancelNewPath;
        private bool isBuildingRoute;
        private bool canContinuePath;
        private bool canFinishPath;
        private bool canCancelMoveNode;
        private bool canCommitMoveNode;
        private bool canPlaceStartAnchor;
        private bool canPlaceEndAnchor;
        private bool canCancelPathInteraction;
        private bool canCommitPlacement;
        private PathEditorPlacementMode placementMode;
        private int? selectedNodeWaitTime;
        private int? pendingWaitNodeIndex;
        private string pendingWaitPathId;
        private int? pendingWaitTime;
        private Task<TrainPathSnapshot> pendingWaitSubmission;
        private PathNodeWaitInfo pendingWaitOperation;
        private int pendingWaitResultVersion;
        private TrainPathWaitOperationOption selectedWaitOperationOption;
        private int? selectedWaitUntilHour;
        private int? selectedWaitUntilMinute;
        private int? selectedUncoupleCarCount;
        private int? selectedWaitOperationSeconds;
        private bool selectedUncoupleKeepRear;
        private int? selectedHornSeconds;
        private bool suppressSelectionCommand;
        private bool suppressWaitTimeCommand;
        private bool suppressWaitOperationCommand;
        private int blockedSaveFeedbackVersion;
        private string blockedSaveStatusMessage;
        private bool isRepairMode;
        private bool canMoveSelectedNode;
        private bool canRepairSelectedNode;
        private bool canRemoveSelectedViaPoint;
        private bool canSetSelectedWaitPoint;
        private bool canClearSelectedWaitPoint;
        private bool canSetSelectedReversalPoint;
        private bool canClearSelectedReversalPoint;
        private int selectedNodeCapabilityIndex = -1;
        private int? pendingSelectedNodeIndex;
        private TrainPathSnapshot pendingSelectedNodeSnapshot;
        private Task<TrainPathSnapshot> pendingNodeSelection;
        private bool canBeginPassingBranch;
        private bool canCompletePassingBranch;
        private bool canRejoinPassingBranchWithVia;
        private bool canCancelPassingBranch;
        private bool canRemovePassingBranch;
        private bool hasPendingPassingBranchCandidate;
        private int commandResultVersion;
        private PassingBranchAuthoringPhase passingBranchPhase;
        private string pathName = string.Empty;
        private string pathStart = string.Empty;
        private string pathEnd = string.Empty;
        private bool playerPath;
        private bool hasPendingAmbiguousSpanCommit;
        private int? inspectedCandidateFromNodeIndex;
        private int? inspectedCandidateToNodeIndex;
        private TrainPathSnapshot presentationSnapshot = TrainPathSnapshot.Empty;
        private Task<TrainPathSnapshot> pendingInlineInput;

        public const int PathsTabIndex = 0;
        public const int EditorTabIndex = 1;
        public const int IssuesTabIndex = 2;

        /// <summary>Candidate rows scoped to the current decision or explicitly inspected issue.</summary>
        public ObservableCollection<TrainPathRouteCandidateItemViewModel> VisibleRouteCandidates { get; } = new ObservableCollection<TrainPathRouteCandidateItemViewModel>();

        /// <summary>One representative candidate per span, allowing every pending span to be selected.</summary>
        public ObservableCollection<TrainPathRouteCandidateItemViewModel> CandidateSpans { get; } = new ObservableCollection<TrainPathRouteCandidateItemViewModel>();

        /// <summary>Whether exactly two saved baselines are checked and ready to combine.</summary>
        public bool CanCombineSelectedPaths => canCombineSelectedPaths;
        /// <summary>Whether the checked paths are being read and combined.</summary>
        public bool IsCombiningPaths => isCombiningPaths;

        public RelayCommand CombineSelectedPathsCommand { get; }
        public RelayCommand CancelPathCombineCommand { get; }
        public RelayCommand AcceptPathCombinationCommand { get; }

        /// <summary>Shell-owned chart action that also works from a floating editor pane.</summary>
        public RelayCommand ShowPathChartCommand { get; set; }

        private ImmutableArray<TrainPathCombinationRow> combinationCandidates = ImmutableArray<TrainPathCombinationRow>.Empty;
        private TrainPathCombinationRow selectedCombinationCandidate;

        /// <summary>Whole-path direction choices, independent of equal-cost route-span candidates.</summary>
        public ImmutableArray<TrainPathCombinationRow> CombinationCandidates => combinationCandidates;

        public bool IsCombinationPanelVisible => !combinationCandidates.IsEmpty;

        public TrainPathCombinationRow SelectedCombinationCandidate
        {
            get => selectedCombinationCandidate;
            set
            {
                if (!SetProperty(ref selectedCombinationCandidate, value))
                    return;
                if (!suppressSelectionCommand && value != null && combinationCandidates.Contains(value))
                    toolWindow.SelectPathCombination(value, PathCombinationAction.Preview);
                AcceptPathCombinationCommand.RaiseCanExecuteChanged();
            }
        }

        private bool CanAcceptPathCombination => SelectedCombinationCandidate != null
            && SelectedCombinationCandidate.RequestVersion == presentationSnapshot.CombineRequestVersion
            && SelectedCombinationCandidate.CandidateIndex == presentationSnapshot.PreviewedCombinationIndex;

        /// <summary>The representative of the span currently displayed in the candidate panel.</summary>
        public TrainPathRouteCandidateItemViewModel SelectedCandidateSpan => CandidateSpans.FirstOrDefault(item =>
            item.FromNodeIndex == VisibleRouteCandidates.FirstOrDefault()?.FromNodeIndex && item.ToNodeIndex == VisibleRouteCandidates.FirstOrDefault()?.ToNodeIndex);

        /// <summary>Forwards the user's desired saved comparison state without changing the authoritative row or editor.</summary>
        public void SetSavedComparison(TrainPathListItemViewModel row, bool selected)
        {
            ArgumentNullException.ThrowIfNull(row);
            if (row.CanCompare)
                toolWindow.ComparePath(row.Comparison, selected);
        }

        /// <summary>Selects a span and previews its first candidate without accepting the pending edit.</summary>
        public void UserSelectCandidateSpan(TrainPathRouteCandidateItemViewModel span)
        {
            if (suppressSelectionCommand || span == null || span == SelectedCandidateSpan || !CandidateSpans.Contains(span))
                return;

            inspectedCandidateFromNodeIndex = span.FromNodeIndex;
            inspectedCandidateToNodeIndex = span.ToNodeIndex;
            UpdateVisibleRouteCandidates();
            ActivateRouteCandidate(span);
        }

        /// <summary>Whether the authoritative editor is awaiting a tentative main-route decision.</summary>
        public bool HasPendingAmbiguousSpanCommit => hasPendingAmbiguousSpanCommit;

        /// <summary>Whether a candidate decision or explicit issue inspection is visible.</summary>
        public bool IsCandidatePanelVisible => !IsCombinationPanelVisible && (HasPendingAmbiguousSpanCommit || HasPendingPassingBranchCandidate
            || inspectedCandidateFromNodeIndex.HasValue);

        /// <summary>Whether ordinary entry actions can be presented without interrupting a workflow.</summary>
        public bool IsIdlePanelVisible => !IsCandidatePanelVisible && PlacementMode == PathEditorPlacementMode.None
            && !IsBuildingRoute && PassingBranchPhase == PassingBranchAuthoringPhase.Idle && !IsCombinationPanelVisible;

        /// <summary>Whether placement confirmation and cancellation are applicable.</summary>
        public bool IsPlacementPanelVisible => !IsCandidatePanelVisible && PlacementMode != PathEditorPlacementMode.None
            && !IsBuildingRoute && PassingBranchPhase == PassingBranchAuthoringPhase.Idle;

        /// <summary>Whether progressive route actions are applicable.</summary>
        public bool IsBuildingPanelVisible => !IsCandidatePanelVisible && IsBuildingRoute
            && PassingBranchPhase == PassingBranchAuthoringPhase.Idle;

        /// <summary>Whether a passing rejoin is being selected.</summary>
        public bool IsRejoinPanelVisible => !IsCandidatePanelVisible && PassingBranchPhase == PassingBranchAuthoringPhase.SelectingRejoin;

        /// <summary>Whether the single private forced-via placement and confirmation panel is applicable.</summary>
        public bool IsPassingViaPanelVisible => PassingBranchPhase is PassingBranchAuthoringPhase.PlacingVia
            or PassingBranchAuthoringPhase.ConfirmingVia;

        public TrainPathToolWindowViewModel(TrainPathToolWindow toolWindow, ToolWindowRefreshScheduler scheduler)
            : this(toolWindow, scheduler, PathsTabIndex)
        {
        }

        /// <summary>Constructs the tool with its persisted internal tab before snapshot polling starts.</summary>
        public TrainPathToolWindowViewModel(TrainPathToolWindow toolWindow, ToolWindowRefreshScheduler scheduler, int selectedTabIndex)
            : base(scheduler, ToolWindowRefreshScheduler.BaseInterval)
        {
            ArgumentNullException.ThrowIfNull(toolWindow);

            this.toolWindow = toolWindow;
            SelectedTabIndex = selectedTabIndex;
            TogglePathFilterRowCommand = new RelayCommand(_ =>
            {
                if (string.IsNullOrEmpty(SearchText))
                    IsPathFilterRowVisible = !IsPathFilterRowVisible;
            });
            UndoCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.Undo()), _ => CanUndo);
            RedoCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.Redo()), _ => CanRedo);
            SnapToTrackCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.SnapToTrack()), _ => CanSnapToTrack);
            ReversePathCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.ReversePath()), _ => CanReversePath);
            CombineSelectedPathsCommand = new RelayCommand(_ =>
            {
                toolWindow.CombineSelectedPaths(true);
                isCombiningPaths = true;
                NotifyCombineCapabilities();
            }, _ => CanCombineSelectedPaths && !IsCombiningPaths);
            CancelPathCombineCommand = new RelayCommand(_ => toolWindow.CombineSelectedPaths(false), _ => IsCombiningPaths);
            AcceptPathCombinationCommand = new RelayCommand(_ => toolWindow.SelectPathCombination(SelectedCombinationCandidate, PathCombinationAction.Accept),
                _ => CanAcceptPathCombination);
            MoveSelectedNodeCommand = new RelayCommand(_ => MoveSelectedNode(), _ => CanMoveSelectedNode);
            CommitMoveNodeCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CommitMoveNode()), _ => CanCommitMoveNode);
            CancelMoveNodeCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CancelMoveNode()), _ => CanCancelMoveNode);
            SetStartHereCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.BeginStartAnchorPlacement()), _ => CanPlaceStartAnchor);
            SetEndHereCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.BeginEndAnchorPlacement()), _ => CanPlaceEndAnchor);
            CommitPlacementCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CommitPlacement()), _ => CanCommitPlacement);
            CancelPathInteractionCommand = new RelayCommand(_ => CancelPathInteraction(), _ => CanCancelPathInteraction || IsCandidatePanelVisible);
            RepairSelectedNodeCommand = new RelayCommand(_ => RepairSelectedNode(), _ => CanRepairSelectedNode);
            ClearWaitPointCommand = new RelayCommand(_ => ClearWaitPoint(), _ => CanClearSelectedWaitPoint);
            ApplyWaitOperationCommand = new RelayCommand(_ => ApplySelectedWaitOperation(), _ => CanApplySelectedWaitOperation);
            ToggleReversalPointCommand = new RelayCommand(_ => ToggleReversalPoint(), _ => CanToggleSelectedReversalPoint);
            AddViaPointCommand = new RelayCommand(_ => AddViaPoint(), _ => CanAddViaPoint);
            RemoveViaPointCommand = new RelayCommand(_ => RemoveViaPoint(), _ => CanRemoveViaPoint);
            BeginPassingBranchCommand = new RelayCommand(_ => BeginPassingBranch(), _ => CanBeginPassingBranch);
            CompletePassingBranchCommand = new RelayCommand(_ => CompletePassingBranch(), _ => CanCompletePassingBranch);
            RejoinPassingBranchWithViaCommand = new RelayCommand(_ =>
            {
                if (SelectedNode != null)
                {
                    int nodeIndex = SelectedNode.Index;
                    toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.RejoinPassingBranchWithVia(nodeIndex));
                }
            }, _ => CanRejoinPassingBranchWithVia);
            CancelPassingBranchCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CancelPassingBranch()), _ => CanCancelPassingBranch);
            RemovePassingBranchCommand = new RelayCommand(_ => RemovePassingBranch(), _ => CanRemovePassingBranch);
            NewPathCommand = new RelayCommand(_ => toolWindow.StartNewPathPlacement(), _ => CanCreatePath);
            CancelNewPathCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CancelNewPath()), _ => CanCancelNewPath);
            ContinuePathCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.ContinuePath()), _ => CanContinuePath);
            FinishPathCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.FinishPath()), _ => CanFinishPath);
            SavePathCommand = new RelayCommand(_ => toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.SavePath()), _ => CanSavePath);
            ValidateAllPathsCommand = new RelayCommand(_ => ValidateAllPaths(), _ => CanValidatePaths);
            AcceptRouteCandidateCommand = new RelayCommand(_ => AcceptRouteCandidate(), _ => CanAcceptRouteCandidate);
            RepairDiagnosticCommand = new RelayCommand(_ => RepairDiagnostic(), _ => CanRepairDiagnostic);
            ShowDiagnosticRouteCandidatesCommand = new RelayCommand(_ => NavigateToRouteCandidates(SelectedDiagnostic), _ => SelectedDiagnostic?.IsAmbiguousRoute == true);
            Diagnostics.CollectionChanged += (_, _) => OnPropertyChanged(nameof(IssuesTabHeader));
            RefreshWaitOperationOptions();
            UpdateSelectedNodeDetailRows();
        }

        public PassingBranchAuthoringPhase PassingBranchPhase
        {
            get => passingBranchPhase;
            private set => SetProperty(ref passingBranchPhase, value);
        }

        /// <summary>
        /// Wait time of the selected node. Entering a positive value creates or updates a wait point; clearing
        /// the value or entering zero removes an existing wait point.
        /// </summary>
        public int? SelectedNodeWaitTime
        {
            get => selectedNodeWaitTime;
            set
            {
                if (!SetProperty(ref selectedNodeWaitTime, value))
                    return;

                OnPropertyChanged(nameof(DraftBasicWaitTime));
                ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(CanApplySelectedWaitOperation));
                if (suppressWaitTimeCommand)
                    return;

                if (value is int waitTime && waitTime > 0 && CanSetSelectedWaitPoint)
                {
                    TrackSubmittedWaitCommand(value);
                    int nodeIndex = SelectedNode.Index;
                    pendingWaitSubmission = ExecuteInlineInput(bridge => bridge.SetWaitPoint(nodeIndex, waitTime));
                }
                else if ((!value.HasValue || value.Value == 0) && CanClearSelectedWaitPoint)
                {
                    TrackSubmittedWaitCommand(value);
                    int nodeIndex = SelectedNode.Index;
                    pendingWaitSubmission = ExecuteInlineInput(bridge => bridge.ClearWaitPoint(nodeIndex));
                }
                else
                {
                    pendingWaitNodeIndex = null;
                    pendingWaitOperation = null;
                    SyncWaitTimeFromSelectedNode();
                    SetStatusMessage(CatalogManager.Catalog.GetString("Wait time cannot be changed on this node. Use Clear Wait Point to remove existing wait data when available."), true);
                }
            }
        }

        public int? DraftBasicWaitTime
        {
            get => SelectedNodeWaitTime;
            set => SetProperty(ref selectedNodeWaitTime, value);
        }

        public string Title => toolWindow.Title;

        public ObservableCollection<TrainPathWaitOperationOption> WaitOperationOptions { get; } = new ObservableCollection<TrainPathWaitOperationOption>();

        public TrainPathWaitOperationOption SelectedWaitOperationOption
        {
            get => selectedWaitOperationOption;
            set
            {
                if (!SetProperty(ref selectedWaitOperationOption, value))
                    return;
                NotifyWaitOperationChanged();
                if (!suppressWaitOperationCommand)
                    InitializeWaitOperationParameters(value?.OperationType ?? WaitOperationType.None);
            }
        }

        public WaitOperationType SelectedWaitOperationType => SelectedWaitOperationOption?.OperationType ?? WaitOperationType.None;
        public bool IsBasicWaitOperation => SelectedWaitOperationType == WaitOperationType.BasicWait;
        public bool IsWaitUntilOperation => SelectedWaitOperationType == WaitOperationType.WaitUntil;
        public bool IsUncoupleOperation => SelectedWaitOperationType == WaitOperationType.Uncouple;
        public bool IsHornOperation => SelectedWaitOperationType == WaitOperationType.Horn;
        public bool IsUnknownWaitOperation => SelectedWaitOperationType == WaitOperationType.Unknown;
        public bool IsAdvancedWaitOperation => SelectedWaitOperationType is WaitOperationType.WaitUntil or WaitOperationType.Uncouple
            or WaitOperationType.JoinSplit or WaitOperationType.PassRedSignal or WaitOperationType.Horn;
        public bool IsParameterlessWaitOperation => SelectedWaitOperationType is WaitOperationType.JoinSplit or WaitOperationType.PassRedSignal;
        internal bool IsClearWaitDraft => SelectedWaitOperationOption?.OperationType == WaitOperationType.None;
        public int? SelectedWaitRawCode => SelectedNode?.WaitTime;
        public string SelectedWaitRawCodeDescription => SelectedWaitRawCode.HasValue
            ? CatalogManager.Catalog.GetString("Imported operation code {0} is not editable here; clear it or preserve it unchanged.", SelectedWaitRawCode.Value)
            : string.Empty;

        public int? SelectedWaitUntilHour
        {
            get => selectedWaitUntilHour;
            set
            {
                if (SetProperty(ref selectedWaitUntilHour, value))
                    ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
            }
        }

        public int? SelectedWaitUntilMinute
        {
            get => selectedWaitUntilMinute;
            set
            {
                if (SetProperty(ref selectedWaitUntilMinute, value))
                    ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
            }
        }

        public int? SelectedUncoupleCarCount
        {
            get => selectedUncoupleCarCount;
            set
            {
                if (SetProperty(ref selectedUncoupleCarCount, value))
                    ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
            }
        }

        public int? SelectedWaitOperationSeconds
        {
            get => selectedWaitOperationSeconds;
            set
            {
                if (SetProperty(ref selectedWaitOperationSeconds, value))
                    ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
            }
        }

        public bool SelectedUncoupleKeepRear
        {
            get => selectedUncoupleKeepRear;
            set
            {
                if (SetProperty(ref selectedUncoupleKeepRear, value))
                {
                    OnPropertyChanged(nameof(KeepRearChoiceIndex));
                    ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
                }
            }
        }

        public int? SelectedHornSeconds
        {
            get => selectedHornSeconds;
            set
            {
                if (SetProperty(ref selectedHornSeconds, value))
                {
                    OnPropertyChanged(nameof(DraftHornSeconds));
                    OnPropertyChanged(nameof(HornPatternChoiceIndex));
                    ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
                }
            }
        }

        public int KeepRearChoiceIndex
        {
            get => SelectedUncoupleKeepRear ? 1 : 0;
            set => SelectedUncoupleKeepRear = value == 1;
        }

        public int HornPatternChoiceIndex
        {
            get => SelectedHornSeconds == 11 ? 1 : 0;
            set => SelectedHornSeconds = value == 1 ? 11 : DraftHornSeconds;
        }

        public int? DraftHornSeconds
        {
            get => SelectedHornSeconds == 11 ? 1 : SelectedHornSeconds;
            set => SelectedHornSeconds = value;
        }

        public ObservableCollection<TrainPathListItemViewModel> Paths { get; } = new ObservableCollection<TrainPathListItemViewModel>();

        public ObservableCollection<TrainPathNodeItemViewModel> Nodes { get; } = new ObservableCollection<TrainPathNodeItemViewModel>();

        public ObservableCollection<DebugToolWindowRowViewModel> SelectedNodeDetailRows { get; } = new ObservableCollection<DebugToolWindowRowViewModel>();
        public ObservableCollection<DebugToolWindowRowViewModel> SelectedNodeTechnicalRows { get; } = new ObservableCollection<DebugToolWindowRowViewModel>();

        public bool CanEditWaitOperation => CanSetSelectedWaitPoint && CommittedWaitOperation?.WaitOperation != WaitOperationType.Unknown;
        public bool CanSelectNoWaitPoint => CanClearSelectedWaitPoint || CanEditWaitOperation && !SelectedWaitRawCode.HasValue;
        public bool CanSelectWaitOperation => CanEditWaitOperation || CanClearSelectedWaitPoint;

        public string ReadOnlyWaitOperationSummary
        {
            get
            {
                Catalog catalog = CatalogManager.Catalog;
                PathNodeWaitInfo operation = CommittedWaitOperation;
                return operation == null
                    ? catalog.GetString("No wait operation.")
                    : operation.WaitOperation switch
                {
                    WaitOperationType.Unknown => SelectedWaitRawCodeDescription,
                    WaitOperationType.BasicWait => catalog.GetString("Basic wait ({0} s)", (int)operation.Duration.TotalSeconds),
                    WaitOperationType.WaitUntil => catalog.GetString("Wait until {0}", operation.TimeOfDay.ToString(@"hh\:mm", System.Globalization.CultureInfo.InvariantCulture)),
                    WaitOperationType.Horn when operation.Duration.TotalSeconds == 11 => catalog.GetString("American sequence"),
                    WaitOperationType.Horn => catalog.GetString("Blow horn ({0} s)", (int)operation.Duration.TotalSeconds),
                    WaitOperationType.Uncouple => operation.KeepRear
                        ? catalog.GetString("Keep {0} rear cars and wait {1} s", operation.CarCount, (int)operation.Duration.TotalSeconds)
                        : catalog.GetString("Keep {0} front cars and wait {1} s", operation.CarCount, (int)operation.Duration.TotalSeconds),
                    _ => WaitOperationOptions.First(option => option.OperationType == operation.WaitOperation).DisplayName,
                };
            }
        }

        private PathNodeWaitInfo CommittedWaitOperation => SelectedWaitRawCode is int code ? PathWaitOperationCodec.FromMstsWaitTime(code) : null;

        public ObservableCollection<DebugToolWindowRowViewModel> Metadata { get; } = new ObservableCollection<DebugToolWindowRowViewModel>();

        public string PathName
        {
            get => pathName;
            set => SetProperty(ref pathName, value);
        }

        public string PathStart
        {
            get => pathStart;
            set => SetProperty(ref pathStart, value);
        }

        public string PathEnd
        {
            get => pathEnd;
            set => SetProperty(ref pathEnd, value);
        }

        public bool PlayerPath
        {
            get => playerPath;
            set => SetProperty(ref playerPath, value);
        }

        public void CommitMetadata()
        {
            string name = PathName;
            string start = PathStart;
            string end = PathEnd;
            bool isPlayerPath = PlayerPath;
            ExecuteInlineInput(bridge => bridge.SetMetadata(name, start, end, isPlayerPath));
        }

        private Task<TrainPathSnapshot> ExecuteInlineInput(Action<TrainPathToolWindow> command)
        {
            TaskCompletionSource<TrainPathSnapshot> completion = new TaskCompletionSource<TrainPathSnapshot>();
            pendingInlineInput = completion.Task;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, command, acknowledged => completion.SetResult(acknowledged));
            return completion.Task;
        }

        /// <summary>The immutable presentation in which a buffered edit begins.</summary>
        public TrainPathSnapshot DisplayedSnapshot => presentationSnapshot;

        /// <summary>The latest queued text edit or node selection, including commits made before menu opening.</summary>
        public Task<TrainPathSnapshot> PendingInlineInput => pendingInlineInput;

        /// <summary>Checks published owner and lifetime only, allowing ordinary edits but not same-name reloads.</summary>
        public bool IsDisplayedPathCurrent(TrainPathSnapshot displayed)
        {
            TrainPathSnapshot published = toolWindow.CaptureTrainPathSnapshot();
            return displayed != null && ReferenceEquals(displayed.PathEditorOwner, presentationSnapshot.PathEditorOwner)
                && displayed.PathLifetime == presentationSnapshot.PathLifetime
                && ReferenceEquals(displayed.PathEditorOwner, published.PathEditorOwner) && displayed.PathLifetime == published.PathLifetime;
        }

        /// <summary>Applies an edit acknowledgement through the same full synchronization used by polling.</summary>
        public bool ApplyInlineInputAcknowledgement(Task<TrainPathSnapshot> pending, TrainPathSnapshot displayed, TrainPathSnapshot acknowledged)
        {
            if (ReferenceEquals(pendingInlineInput, pending))
                pendingInlineInput = null;
            if (ReferenceEquals(pendingNodeSelection, pending) && acknowledged == null)
                pendingSelectedNodeIndex = null;
            if (acknowledged == null || !IsDisplayedPathCurrent(displayed)
                || !ReferenceEquals(acknowledged, toolWindow.CaptureTrainPathSnapshot()))
                return false;

            ApplySnapshot(acknowledged);
            return true;
        }

        /// <summary>The displayed immutable ownership witness; reading it never accesses the editor.</summary>
        public PathEditorMenuRequest NodeMenuOwnership => presentationSnapshot.NodeMenuOwnership;

        /// <summary>Compares only published witnesses, without reading live editor state on WPF.</summary>
        public bool IsNodeMenuOwnershipCurrent(PathEditorMenuRequest ownership)
            => ReferenceEquals(ownership, NodeMenuOwnership)
                && ReferenceEquals(ownership, toolWindow.CaptureTrainPathSnapshot().NodeMenuOwnership);

        /// <summary>Requests entries for the captured node and ownership on the game owner.</summary>
        public void RequestNodeMenu(PathEditorMenuRequest ownership, int nodeIndex, Action<PathEditorMenuRequest> completed)
            => toolWindow.RequestNodeMenu(ownership, nodeIndex, completed);

        /// <summary>Executes an entry against its menu-construction owner, not the editor present at click time.</summary>
        public void ExecuteNodeAction(PathEditorMenuRequest request, MapContextMenuItem action)
            => toolWindow.ExecuteNodeAction(request, action);

        /// <summary>Equal-cost route candidates of the current path's ambiguous spans.</summary>
        public ObservableCollection<TrainPathRouteCandidateItemViewModel> RouteCandidates { get; } = new ObservableCollection<TrainPathRouteCandidateItemViewModel>();

        /// <summary>Resolver, Simulator-event, and blocked-save diagnostics of the current path.</summary>
        public ObservableCollection<TrainPathDiagnosticItemViewModel> Diagnostics { get; } = new ObservableCollection<TrainPathDiagnosticItemViewModel>();

        public string IssuesTabHeader => CatalogManager.Catalog.GetString("Issues ({0})", Diagnostics.Count);

        public RelayCommand UndoCommand { get; }

        public RelayCommand RedoCommand { get; }

        public RelayCommand SnapToTrackCommand { get; }

        /// <summary>Reverses a supported whole main path through the authoritative editor command.</summary>
        public RelayCommand ReversePathCommand { get; }

        public RelayCommand MoveSelectedNodeCommand { get; }

        public RelayCommand CommitMoveNodeCommand { get; }

        public RelayCommand CancelMoveNodeCommand { get; }

        public RelayCommand SetStartHereCommand { get; }

        public RelayCommand SetEndHereCommand { get; }

        public RelayCommand CommitPlacementCommand { get; }

        public RelayCommand CancelPathInteractionCommand { get; }

        public RelayCommand RepairSelectedNodeCommand { get; }

        /// <summary>Clears wait flags and payload through the selected node's authoritative command.</summary>
        public RelayCommand ClearWaitPointCommand { get; }

        /// <summary>Applies the selected validated basic or advanced operation to the selected node.</summary>
        public RelayCommand ApplyWaitOperationCommand { get; }

        public RelayCommand ToggleReversalPointCommand { get; }

        public RelayCommand AddViaPointCommand { get; }

        public RelayCommand RemoveViaPointCommand { get; }

        public RelayCommand BeginPassingBranchCommand { get; }

        public RelayCommand CompletePassingBranchCommand { get; }

        /// <summary>Selects a structural rejoin before materialization and starts guided via placement.</summary>
        public RelayCommand RejoinPassingBranchWithViaCommand { get; }

        public RelayCommand CancelPassingBranchCommand { get; }

        public RelayCommand RemovePassingBranchCommand { get; }

        public RelayCommand NewPathCommand { get; }

        public RelayCommand CancelNewPathCommand { get; }

        public RelayCommand ContinuePathCommand { get; }

        public RelayCommand FinishPathCommand { get; }

        public RelayCommand SavePathCommand { get; }

        public RelayCommand ValidateAllPathsCommand { get; }

        public RelayCommand AcceptRouteCandidateCommand { get; }

        public RelayCommand RepairDiagnosticCommand { get; }
        public RelayCommand ShowDiagnosticRouteCandidatesCommand { get; }

        public bool CanAcceptRouteCandidate => (!IsRepairMode || HasPendingAmbiguousSpanCommit)
            && SelectedRouteCandidate != null && VisibleRouteCandidates.Contains(SelectedRouteCandidate);

        public bool CanRepairDiagnostic => SelectedDiagnostic?.CanRepair == true && !CanCancelPathInteraction;

        /// <summary>Whether the selected path has fatal diagnostics and is safely loaded as raw authored data.</summary>
        public bool IsRepairMode
        {
            get => isRepairMode;
            private set
            {
                if (!SetProperty(ref isRepairMode, value))
                    return;

                OnPropertyChanged(nameof(AreRepairNodeActionsVisible));
                AcceptRouteCandidateCommand.RaiseCanExecuteChanged();
                AddViaPointCommand.RaiseCanExecuteChanged();
                RemoveViaPointCommand.RaiseCanExecuteChanged();
                BeginPassingBranchCommand.RaiseCanExecuteChanged();
                CompletePassingBranchCommand.RaiseCanExecuteChanged();
                RemovePassingBranchCommand.RaiseCanExecuteChanged();
                BeginPassingBranchCommand.RaiseCanExecuteChanged();
                CompletePassingBranchCommand.RaiseCanExecuteChanged();
                CancelPassingBranchCommand.RaiseCanExecuteChanged();
                RemovePassingBranchCommand.RaiseCanExecuteChanged();
                ToggleReversalPointCommand.RaiseCanExecuteChanged();
                ContinuePathCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Whether repair-only selected-node actions should be presented in the Path Nodes toolbar.</summary>
        public bool AreRepairNodeActionsVisible => IsRepairMode;

        public PathEditorPlacementMode PlacementMode
        {
            get => placementMode;
            private set => SetProperty(ref placementMode, value);
        }

        public bool IsBuildingRoute
        {
            get => isBuildingRoute;
            private set
            {
                if (SetProperty(ref isBuildingRoute, value))
                    ContinuePathCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanContinuePath
        {
            get => canContinuePath;
            private set
            {
                if (SetProperty(ref canContinuePath, value))
                    ContinuePathCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanFinishPath
        {
            get => canFinishPath;
            private set
            {
                if (SetProperty(ref canFinishPath, value))
                    FinishPathCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanCancelNewPath
        {
            get => canCancelNewPath;
            private set
            {
                if (SetProperty(ref canCancelNewPath, value))
                    CancelNewPathCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanPlaceStartAnchor
        {
            get => canPlaceStartAnchor;
            private set
            {
                if (SetProperty(ref canPlaceStartAnchor, value))
                    SetStartHereCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanPlaceEndAnchor
        {
            get => canPlaceEndAnchor;
            private set
            {
                if (SetProperty(ref canPlaceEndAnchor, value))
                    SetEndHereCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanCancelPathInteraction
        {
            get => canCancelPathInteraction;
            private set
            {
                if (SetProperty(ref canCancelPathInteraction, value))
                {
                    CancelPathInteractionCommand.RaiseCanExecuteChanged();
                    ContinuePathCommand.RaiseCanExecuteChanged();
                    MoveSelectedNodeCommand.RaiseCanExecuteChanged();
                    RepairSelectedNodeCommand.RaiseCanExecuteChanged();
                    ToggleReversalPointCommand.RaiseCanExecuteChanged();
                    NotifySelectedNodeEventCapabilities();
                    AddViaPointCommand.RaiseCanExecuteChanged();
                    RemoveViaPointCommand.RaiseCanExecuteChanged();
                    AcceptRouteCandidateCommand.RaiseCanExecuteChanged();
                    RepairDiagnosticCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanCommitPlacement
        {
            get => canCommitPlacement;
            private set
            {
                if (SetProperty(ref canCommitPlacement, value))
                    CommitPlacementCommand.RaiseCanExecuteChanged();
            }
        }

        public int SelectedTabIndex
        {
            get => selectedTabIndex;
            set => SetProperty(ref selectedTabIndex, value is PathsTabIndex or EditorTabIndex or IssuesTabIndex ? value : PathsTabIndex);
        }

        /// <summary>Currently selected resolver diagnostic.</summary>
        public TrainPathDiagnosticItemViewModel SelectedDiagnostic
        {
            get => selectedDiagnostic;
            private set
            {
                if (SetProperty(ref selectedDiagnostic, value))
                {
                    RepairDiagnosticCommand.RaiseCanExecuteChanged();
                    ShowDiagnosticRouteCandidatesCommand.RaiseCanExecuteChanged();
                }
            }
        }

        /// <summary>
        /// Handles a user-initiated diagnostic pick from the view's SelectionChanged handler. See
        /// <see cref="Views.ToolWindowSelection"/> for why selection is delivered this way rather than through a
        /// TwoWay binding.
        /// </summary>
        public void UserSelectDiagnostic(TrainPathDiagnosticItemViewModel value)
        {
            if (suppressSelectionCommand)
                return;

            if (value != null && value == SelectedDiagnostic)
                RestoreDiagnosticSelection(null);
            ActivateDiagnostic(value);
        }

        private void ActivateDiagnostic(TrainPathDiagnosticItemViewModel value)
        {
            if (EqualityComparer<TrainPathDiagnosticItemViewModel>.Default.Equals(selectedDiagnostic, value))
                return;

            SelectedDiagnostic = value;

            if (value == null)
            {
                toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.HighlightDiagnosticTarget(-1, -1, -1));
                return;
            }

            int nodeIndex = value.NodeIndex;
            int fromNodeIndex = value.FromNodeIndex;
            int toNodeIndex = value.ToNodeIndex;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.HighlightDiagnosticTarget(nodeIndex, fromNodeIndex, toNodeIndex));
        }

        /// <summary>
        /// Currently selected route candidate. Selecting a candidate previews it on the map; clearing the
        /// selection discards the preview.
        /// </summary>
        public TrainPathRouteCandidateItemViewModel SelectedRouteCandidate
        {
            get => selectedRouteCandidate;
            private set
            {
                if (SetProperty(ref selectedRouteCandidate, value))
                    AcceptRouteCandidateCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Handles a user-initiated route candidate pick; see <see cref="UserSelectDiagnostic"/>.</summary>
        public void UserSelectRouteCandidate(TrainPathRouteCandidateItemViewModel value)
        {
            if (suppressSelectionCommand)
                return;

            ActivateRouteCandidate(value);
        }

        private void ActivateRouteCandidate(TrainPathRouteCandidateItemViewModel value)
        {
            if (EqualityComparer<TrainPathRouteCandidateItemViewModel>.Default.Equals(selectedRouteCandidate, value))
                return;

            SelectedRouteCandidate = value;

            if (value == null)
            {
                toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.ClearRouteCandidatePreview());
                return;
            }

            int fromNodeIndex = value.FromNodeIndex;
            int candidateIndex = value.CandidateIndex;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.PreviewRouteCandidate(fromNodeIndex, candidateIndex));
        }

        public bool CanUndo
        {
            get => canUndo;
            private set
            {
                if (SetProperty(ref canUndo, value))
                    UndoCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanCancelMoveNode
        {
            get => canCancelMoveNode;
            private set
            {
                if (SetProperty(ref canCancelMoveNode, value))
                {
                    CancelMoveNodeCommand.RaiseCanExecuteChanged();
                    MoveSelectedNodeCommand.RaiseCanExecuteChanged();
                    RepairDiagnosticCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public bool CanCommitMoveNode
        {
            get => canCommitMoveNode;
            private set
            {
                if (SetProperty(ref canCommitMoveNode, value))
                    CommitMoveNodeCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanMoveSelectedNode => canMoveSelectedNode && IsSelectedCapabilityNode() && !CanCancelPathInteraction;

        public bool CanRepairSelectedNode => canRepairSelectedNode && IsSelectedCapabilityNode() && !CanCancelPathInteraction;

        /// <summary>Whether the editor permits a positive wait on the current selected node.</summary>
        public bool CanSetSelectedWaitPoint => canSetSelectedWaitPoint && CanEditSelectedNodeEvents;

        /// <summary>Whether the editor permits clearing wait flags or payload, including in repair mode.</summary>
        public bool CanClearSelectedWaitPoint => canClearSelectedWaitPoint && CanEditSelectedNodeEvents;

        /// <summary>Whether the editor permits setting a reversal on the current selected node.</summary>
        public bool CanSetSelectedReversalPoint => canSetSelectedReversalPoint && CanEditSelectedNodeEvents;

        /// <summary>Whether the editor permits clearing a reversal, including in repair mode.</summary>
        public bool CanClearSelectedReversalPoint => canClearSelectedReversalPoint && CanEditSelectedNodeEvents;

        /// <summary>Whether the applicable set or clear reversal command is available.</summary>
        public bool CanToggleSelectedReversalPoint => SelectedNode?.HasReversalPoint == true
            ? CanClearSelectedReversalPoint : CanSetSelectedReversalPoint;

        private bool CanEditSelectedNodeEvents => IsSelectedCapabilityNode() && !CanCancelPathInteraction
            && !HasPendingAmbiguousSpanCommit && !HasPendingPassingBranchCandidate
            && PassingBranchPhase == PassingBranchAuthoringPhase.Idle;

        /// <summary>Whether positive wait editing is available; clearing has a separate command.</summary>
        public bool CanEditSelectedNodeWaitTime => CanSetSelectedWaitPoint;

        public bool CanApplySelectedWaitOperation => CanSetSelectedWaitPoint
            && TryBuildSelectedWaitOperation(out _, out _);

        public bool CanAddViaPoint => !IsRepairMode && SelectedNode != null && !CanCancelPathInteraction;

        public bool CanRemoveViaPoint => canRemoveSelectedViaPoint && IsSelectedCapabilityNode() && !CanCancelPathInteraction;

        public bool CanBeginPassingBranch => canBeginPassingBranch && IsSelectedCapabilityNode();

        public bool CanCompletePassingBranch => canCompletePassingBranch && IsSelectedCapabilityNode();

        /// <summary>Whether the selected main node can become the guided branch's structural rejoin.</summary>
        public bool CanRejoinPassingBranchWithVia => canRejoinPassingBranchWithVia && IsSelectedCapabilityNode();

        public bool CanCancelPassingBranch => canCancelPassingBranch;

        public bool CanRemovePassingBranch => canRemovePassingBranch && IsSelectedCapabilityNode();

        public bool HasPendingPassingBranchCandidate
        {
            get => hasPendingPassingBranchCandidate;
            private set => SetProperty(ref hasPendingPassingBranchCandidate, value);
        }

        public bool CanRedo
        {
            get => canRedo;
            private set
            {
                if (SetProperty(ref canRedo, value))
                    RedoCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanSnapToTrack
        {
            get => canSnapToTrack;
            private set
            {
                if (SetProperty(ref canSnapToTrack, value))
                    SnapToTrackCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanCreatePath
        {
            get => canCreatePath;
            private set
            {
                if (SetProperty(ref canCreatePath, value))
                    NewPathCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Whether the latest editor snapshot permits bounded whole-path reversal.</summary>
        public bool CanReversePath
        {
            get => canReversePath;
            private set
            {
                if (SetProperty(ref canReversePath, value))
                    ReversePathCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanValidatePaths
        {
            get => canValidatePaths;
            private set
            {
                if (SetProperty(ref canValidatePaths, value))
                    ValidateAllPathsCommand.RaiseCanExecuteChanged();
            }
        }

        public bool CanSavePath
        {
            get => canSavePath;
            private set
            {
                if (SetProperty(ref canSavePath, value))
                    SavePathCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Toggles the lower header row only when no path-name filter is active.</summary>
        public RelayCommand TogglePathFilterRowCommand { get; }

        /// <summary>List-wide filter-row visibility, retained across focus changes and refreshes.</summary>
        public bool IsPathFilterRowVisible
        {
            get => isPathFilterRowVisible;
            private set => SetProperty(ref isPathFilterRowVisible, value);
        }

        public string SearchText
        {
            get => searchText;
            set
            {
                if (SetProperty(ref searchText, value))
                {
                    if (!string.IsNullOrEmpty(searchText))
                        IsPathFilterRowVisible = true;
                    ApplyPathFilter();
                }
            }
        }

        public string StatusMessage
        {
            get => statusMessage;
            private set => SetProperty(ref statusMessage, value);
        }

        public bool StatusMessageIsWarning
        {
            get => statusMessageIsWarning;
            private set => SetProperty(ref statusMessageIsWarning, value);
        }

        public bool HasActivePath => snapshotSelectedPathId != null;

        public TrainPathListItemViewModel SelectedPath
        {
            get => selectedPath;
            private set => SetProperty(ref selectedPath, value);
        }

        /// <summary>Whether row actions still target the selected path published by the editor snapshot.</summary>
        public bool IsActivePathActionTarget(TrainPathListItemViewModel path)
        {
            return path != null && string.Equals(path.Id, SelectedPath?.Id, StringComparison.Ordinal)
                && string.Equals(path.Id, snapshotSelectedPathId, StringComparison.Ordinal);
        }

        /// <summary>Handles a user-initiated path pick; see <see cref="UserSelectDiagnostic"/>.</summary>
        public void UserSelectPath(TrainPathListItemViewModel value)
        {
            if (suppressSelectionCommand || EqualityComparer<TrainPathListItemViewModel>.Default.Equals(selectedPath, value))
                return;

            SelectedPath = value;
            SetStatusMessage(string.Empty, false);
            // Switching path reloads the node list, so drop any pending node target from the old path.
            pendingSelectedNodeIndex = null;
            toolWindow.SelectPath(value?.Id);
        }

        public TrainPathNodeItemViewModel SelectedNode
        {
            get => selectedNode;
            private set
            {
                if (SetProperty(ref selectedNode, value))
                    NotifySelectedNodeEventCapabilities();
            }
        }

        /// <summary>Handles a user-initiated node pick; see <see cref="UserSelectDiagnostic"/>.</summary>
        public void UserSelectNode(TrainPathNodeItemViewModel value)
        {
            if (suppressSelectionCommand || EqualityComparer<TrainPathNodeItemViewModel>.Default.Equals(selectedNode, value))
                return;

            // Record the pending target so an in-flight refresh snapshot (which still carries the bridge's
            // previous SelectedNodeIndex until the highlight below is processed on the game thread) does not
            // briefly restore the old node and cause the selection to flicker back and forth.
            pendingSelectedNodeIndex = value?.Index ?? -1;
            pendingSelectedNodeSnapshot = presentationSnapshot;

            pendingWaitNodeIndex = null;
            pendingWaitOperation = null;
            selectedNodeCapabilityIndex = -1;
            SelectedNode = value;
            int nodeIndex = value?.Index ?? -1;
            pendingNodeSelection = ExecuteInlineInput(bridge => bridge.HighlightNode(nodeIndex));
            SyncWaitTimeFromSelectedNode();
            UpdateSelectedNodeDetailRows();
            MoveSelectedNodeCommand.RaiseCanExecuteChanged();
            RepairSelectedNodeCommand.RaiseCanExecuteChanged();
            ToggleReversalPointCommand.RaiseCanExecuteChanged();
            AddViaPointCommand.RaiseCanExecuteChanged();
            RemoveViaPointCommand.RaiseCanExecuteChanged();
        }

        protected override void OnStarted() => toolWindow.Active = true;

        protected override void OnStopped() => toolWindow.Active = false;

        protected override void Refresh()
        {
            Task<TrainPathSnapshot> pending = pendingInlineInput;
            TrainPathSnapshot snapshot = toolWindow.CaptureTrainPathSnapshot();
            ApplySnapshot(snapshot);
            // A completion during synchronization may publish a newer snapshot or a newer input.
            // Retire only the barrier whose current authoritative state was fully reconciled.
            if (pending != null && pending.IsCompleted && ReferenceEquals(pendingInlineInput, pending) && ReferenceEquals(snapshot, toolWindow.CaptureTrainPathSnapshot()))
                pendingInlineInput = null;
        }

        private void ApplySnapshot(TrainPathSnapshot snapshot)
        {
            SyncPaths(snapshot.Paths);
            foreach (TrainPathListItemViewModel path in Paths)
            {
                path.UpdateComparison(snapshot.Comparisons.FirstOrDefault(row => string.Equals(row.Id, path.Id, StringComparison.OrdinalIgnoreCase)));
            }
            if (pendingSelectedNodeIndex.HasValue
                && (!ReferenceEquals(snapshot.PathEditorOwner, pendingSelectedNodeSnapshot.PathEditorOwner)
                    || snapshot.PathLifetime != pendingSelectedNodeSnapshot.PathLifetime
                    || pendingNodeSelection != null && pendingNodeSelection.IsCompletedSuccessfully && pendingNodeSelection.Result == null))
                pendingSelectedNodeIndex = null;
            SyncNodes(snapshot.Nodes, snapshot.SelectedNodeIndex);
            UpdateSelectedNodeDetailRows();
            DebugToolWindowRowViewModel.Sync(Metadata, snapshot.Metadata);
            SyncEditableMetadata(snapshot);
            SyncRouteCandidates(snapshot.RouteCandidates);
            SyncDiagnostics(snapshot.Diagnostics, string.Equals(snapshot.SelectedPathId, presentationSnapshot.SelectedPathId, StringComparison.Ordinal));
            SyncCombinationCandidates(snapshot);
            ApplyPresentationSnapshot(snapshot);
            AcceptPathCombinationCommand.RaiseCanExecuteChanged();
            ApplyBlockedSaveFeedback(snapshot);
            ApplyCommandResultFeedback(snapshot);
            CanUndo = snapshot.CanUndo;
            CanRedo = snapshot.CanRedo;
            CanSnapToTrack = snapshot.CanSnapToTrack;
            CanReversePath = snapshot.CanReversePath;
            IsRepairMode = snapshot.IsRepairMode;
            UpdateSelectedNodeCapabilities(snapshot);
            bool wasMovingNode = CanCancelMoveNode;
            CanCancelMoveNode = snapshot.CanCancelMoveNode;
            CanCommitMoveNode = snapshot.CanCommitMoveNode;
            PlacementMode = snapshot.PlacementMode;
            CanPlaceStartAnchor = snapshot.CanPlaceStartAnchor;
            CanPlaceEndAnchor = snapshot.CanPlaceEndAnchor;
            bool hadCancelablePathInteraction = CanCancelPathInteraction;
            CanCancelPathInteraction = snapshot.CanCancelPathInteraction;
            CanCommitPlacement = snapshot.CanCommitPlacement;
            CanCreatePath = toolWindow.CanCreatePath;
            CanValidatePaths = toolWindow.CanValidatePaths;
            CanSavePath = snapshot.CanSavePath;
            CanCancelNewPath = snapshot.CanCancelNewPath;
            IsBuildingRoute = snapshot.IsBuildingRoute;
            CanContinuePath = snapshot.CanContinuePath;
            CanFinishPath = snapshot.CanFinishPath;
            canBeginPassingBranch = snapshot.CanBeginPassingBranch;
            canCompletePassingBranch = snapshot.CanCompletePassingBranch;
            canRejoinPassingBranchWithVia = snapshot.CanRejoinPassingBranchWithVia;
            canCancelPassingBranch = snapshot.CanCancelPassingBranch;
            canRemovePassingBranch = snapshot.CanRemovePassingBranch;
            HasPendingPassingBranchCandidate = snapshot.HasPendingPassingBranchCandidate;
            PassingBranchPhase = snapshot.PassingBranchPhase;
            UpdateVisibleRouteCandidates();
            NotifySelectedNodeEventCapabilities();
            BeginPassingBranchCommand.RaiseCanExecuteChanged();
            CompletePassingBranchCommand.RaiseCanExecuteChanged();
            CancelPassingBranchCommand.RaiseCanExecuteChanged();
            RejoinPassingBranchWithViaCommand.RaiseCanExecuteChanged();
            OnPropertyChanged(nameof(CanRejoinPassingBranchWithVia));
            RemovePassingBranchCommand.RaiseCanExecuteChanged();

            if (wasMovingNode && !CanCancelMoveNode && IsMoveGuidanceMessage(StatusMessage))
                SetStatusMessage(string.Empty, false);
            if (hadCancelablePathInteraction && !CanCancelPathInteraction && IsMoveGuidanceMessage(StatusMessage))
                SetStatusMessage(string.Empty, false);

            if (!string.Equals(snapshotSelectedPathId, snapshot.SelectedPathId, StringComparison.Ordinal))
            {
                bool hadActivePath = HasActivePath;
                snapshotSelectedPathId = snapshot.SelectedPathId;
                UpdateSelectedPathFromSnapshot();
                if (hadActivePath != HasActivePath)
                    OnPropertyChanged(nameof(HasActivePath));
            }
            if (canCombineSelectedPaths != snapshot.CanCombineSelectedPaths || isCombiningPaths != snapshot.IsCombiningPaths)
            {
                canCombineSelectedPaths = snapshot.CanCombineSelectedPaths;
                isCombiningPaths = snapshot.IsCombiningPaths;
                NotifyCombineCapabilities();
            }
        }

        private void NotifyCombineCapabilities()
        {
            OnPropertyChanged(nameof(CanCombineSelectedPaths));
            OnPropertyChanged(nameof(IsCombiningPaths));
            CombineSelectedPathsCommand.RaiseCanExecuteChanged();
            CancelPathCombineCommand.RaiseCanExecuteChanged();
        }

        private void SyncCombinationCandidates(TrainPathSnapshot snapshot)
        {
            suppressSelectionCommand = true;
            try
            {
                if (!combinationCandidates.SequenceEqual(snapshot.CombinationCandidates))
                {
                    combinationCandidates = snapshot.CombinationCandidates;
                    OnPropertyChanged(nameof(CombinationCandidates));
                }
                SelectedCombinationCandidate = combinationCandidates.FirstOrDefault(row => row.CandidateIndex == snapshot.PreviewedCombinationIndex);
            }
            finally
            {
                suppressSelectionCommand = false;
            }
            if (!combinationCandidates.IsEmpty && (snapshot.CombineRequestVersion != presentationSnapshot.CombineRequestVersion || presentationSnapshot.CombinationCandidates.IsEmpty))
                SelectedTabIndex = EditorTabIndex;
            OnPropertyChanged(nameof(IsCombinationPanelVisible));
        }

        /// <summary>Rebinds localized choice rows after a catalog switch without issuing editor commands.</summary>
        internal void RefreshLocalization()
        {
            OnPropertyChanged(nameof(IssuesTabHeader));
            RefreshWaitOperationOptions();
            UpdateSelectedNodeDetailRows();
            if (combinationCandidates.IsEmpty)
                return;
            suppressSelectionCommand = true;
            try
            {
                TrainPathCombinationRow selected = selectedCombinationCandidate;
                combinationCandidates = combinationCandidates.Select(row => row with { }).ToImmutableArray();
                OnPropertyChanged(nameof(CombinationCandidates));
                selectedCombinationCandidate = null;
                SelectedCombinationCandidate = combinationCandidates.FirstOrDefault(row => row == selected);
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private void RefreshWaitOperationOptions()
        {
            WaitOperationType selectedType = SelectedWaitOperationType;
            WaitOperationOptions.Clear();
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.BasicWait, CatalogManager.Catalog.GetString("Basic wait")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.WaitUntil, CatalogManager.Catalog.GetString("Wait until time")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.Uncouple, CatalogManager.Catalog.GetString("Uncouple and wait")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.JoinSplit, CatalogManager.Catalog.GetString("Join or split")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.PassRedSignal, CatalogManager.Catalog.GetString("Request to pass red signal")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.Horn, CatalogManager.Catalog.GetString("Blow horn")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.Unknown, CatalogManager.Catalog.GetString("Imported operation")));
            WaitOperationOptions.Add(new TrainPathWaitOperationOption(WaitOperationType.None, CatalogManager.Catalog.GetString("No wait point")));
            suppressWaitOperationCommand = true;
            try
            {
                SelectedWaitOperationOption = WaitOperationOptions.First(option => option.OperationType == selectedType);
            }
            finally
            {
                suppressWaitOperationCommand = false;
            }
            OnPropertyChanged(nameof(SelectedWaitRawCodeDescription));
            OnPropertyChanged(nameof(ReadOnlyWaitOperationSummary));
        }

        private void InitializeWaitOperationParameters(WaitOperationType operationType)
        {
            suppressWaitTimeCommand = true;
            try
            {
                if (operationType == WaitOperationType.BasicWait && SelectedNodeWaitTime is null or >= 30000)
                    SelectedNodeWaitTime = 30;
                else if (operationType == WaitOperationType.BasicWait)
                    OnPropertyChanged(nameof(DraftBasicWaitTime));
                SelectedWaitUntilHour = operationType == WaitOperationType.WaitUntil ? 12 : null;
                SelectedWaitUntilMinute = operationType == WaitOperationType.WaitUntil ? 0 : null;
                SelectedUncoupleCarCount = operationType == WaitOperationType.Uncouple ? 1 : null;
                SelectedWaitOperationSeconds = operationType == WaitOperationType.Uncouple ? 0 : null;
                SelectedUncoupleKeepRear = false;
                SelectedHornSeconds = operationType == WaitOperationType.Horn ? 1 : null;
            }
            finally
            {
                suppressWaitTimeCommand = false;
            }
            NotifyWaitOperationChanged();
        }

        private void NotifyWaitOperationChanged()
        {
            OnPropertyChanged(nameof(SelectedWaitOperationType));
            OnPropertyChanged(nameof(IsBasicWaitOperation));
            OnPropertyChanged(nameof(IsWaitUntilOperation));
            OnPropertyChanged(nameof(IsUncoupleOperation));
            OnPropertyChanged(nameof(IsHornOperation));
            OnPropertyChanged(nameof(IsUnknownWaitOperation));
            OnPropertyChanged(nameof(IsAdvancedWaitOperation));
            OnPropertyChanged(nameof(IsParameterlessWaitOperation));
            OnPropertyChanged(nameof(CanApplySelectedWaitOperation));
            ApplyWaitOperationCommand?.RaiseCanExecuteChanged();
        }

        private bool TryBuildSelectedWaitOperation(out PathNodeWaitInfo operation, out string failure)
        {
            operation = null;
            failure = null;
            switch (SelectedWaitOperationType)
            {
                case WaitOperationType.BasicWait:
                    return SelectedNodeWaitTime.HasValue && PathWaitOperationCodec.TryCreateBasicWait(SelectedNodeWaitTime.Value, out operation);
                case WaitOperationType.WaitUntil:
                    return SelectedWaitUntilHour.HasValue && SelectedWaitUntilMinute.HasValue
                        && PathWaitOperationCodec.TryCreateWaitUntil(SelectedWaitUntilHour.Value, SelectedWaitUntilMinute.Value, out operation);
                case WaitOperationType.Uncouple:
                    return SelectedUncoupleCarCount.HasValue && SelectedWaitOperationSeconds.HasValue
                        && PathWaitOperationCodec.TryCreateUncouple(SelectedUncoupleCarCount.Value, SelectedWaitOperationSeconds.Value,
                            SelectedUncoupleKeepRear, out operation);
                case WaitOperationType.JoinSplit:
                    operation = PathWaitOperationCodec.JoinSplit();
                    return true;
                case WaitOperationType.PassRedSignal:
                    operation = PathWaitOperationCodec.PassRedSignal();
                    return true;
                case WaitOperationType.Horn:
                    return SelectedHornSeconds.HasValue && PathWaitOperationCodec.TryCreateHorn(SelectedHornSeconds.Value, out operation);
                default:
                    failure = CatalogManager.Catalog.GetString("Choose a supported wait operation.");
                    return false;
            }
        }

        private void SyncEditableMetadata(TrainPathSnapshot snapshot)
        {
            PathName = snapshot.PathName ?? string.Empty;
            PathStart = snapshot.PathStart ?? string.Empty;
            PathEnd = snapshot.PathEnd ?? string.Empty;
            PlayerPath = snapshot.PlayerPath;
        }

        private void UpdateSelectedNodeCapabilities(TrainPathSnapshot snapshot)
        {
            selectedNodeCapabilityIndex = snapshot.SelectedNodeIndex;
            canMoveSelectedNode = snapshot.CanMoveSelectedNode;
            canRepairSelectedNode = snapshot.CanRepairSelectedNode;
            canRemoveSelectedViaPoint = snapshot.CanRemoveSelectedViaPoint;
            canSetSelectedWaitPoint = snapshot.CanSetSelectedWaitPoint;
            canClearSelectedWaitPoint = snapshot.CanClearSelectedWaitPoint;
            canSetSelectedReversalPoint = snapshot.CanSetSelectedReversalPoint;
            canClearSelectedReversalPoint = snapshot.CanClearSelectedReversalPoint;
            MoveSelectedNodeCommand.RaiseCanExecuteChanged();
            RepairSelectedNodeCommand.RaiseCanExecuteChanged();
            RemoveViaPointCommand.RaiseCanExecuteChanged();
            BeginPassingBranchCommand.RaiseCanExecuteChanged();
            CompletePassingBranchCommand.RaiseCanExecuteChanged();
            RemovePassingBranchCommand.RaiseCanExecuteChanged();
        }

        private void NotifySelectedNodeEventCapabilities()
        {
            OnPropertyChanged(nameof(CanSetSelectedWaitPoint));
            OnPropertyChanged(nameof(CanClearSelectedWaitPoint));
            OnPropertyChanged(nameof(CanEditWaitOperation));
            OnPropertyChanged(nameof(CanSelectNoWaitPoint));
            OnPropertyChanged(nameof(CanSelectWaitOperation));
            OnPropertyChanged(nameof(CanSetSelectedReversalPoint));
            OnPropertyChanged(nameof(CanClearSelectedReversalPoint));
            OnPropertyChanged(nameof(CanToggleSelectedReversalPoint));
            OnPropertyChanged(nameof(CanEditSelectedNodeWaitTime));
            OnPropertyChanged(nameof(CanApplySelectedWaitOperation));
            ClearWaitPointCommand.RaiseCanExecuteChanged();
            ApplyWaitOperationCommand.RaiseCanExecuteChanged();
            ToggleReversalPointCommand.RaiseCanExecuteChanged();
        }

        private void TrackSubmittedWaitCommand(int? value)
        {
            pendingWaitOperation = null;
            pendingWaitNodeIndex = SelectedNode.Index;
            pendingWaitPathId = snapshotSelectedPathId;
            pendingWaitTime = value;
            pendingWaitResultVersion = toolWindow.CaptureTrainPathSnapshot().CommandResultVersion;
        }

        private void TrackSubmittedWaitOperation(PathNodeWaitInfo operation)
        {
            TrackSubmittedWaitCommand(PathWaitOperationCodec.GetMstsWaitCode(operation));
            pendingWaitOperation = operation;
        }

        private bool IsPendingWaitSubmissionCurrent()
        {
            if (pendingWaitOperation == null)
                return SelectedNodeWaitTime == pendingWaitTime || pendingWaitTime == null && IsClearWaitDraft;

            return TryBuildSelectedWaitOperation(out PathNodeWaitInfo current, out _)
                && PathWaitOperationCodec.GetMstsWaitCode(current) == PathWaitOperationCodec.GetMstsWaitCode(pendingWaitOperation);
        }

        private void ApplyCommandResultFeedback(TrainPathSnapshot snapshot)
        {
            if (pendingWaitNodeIndex.HasValue && pendingWaitSubmission is { IsCompletedSuccessfully: true }
                && (pendingWaitSubmission.Result is not TrainPathSnapshot acknowledged
                    || snapshot.CommandResultVersion >= acknowledged.CommandResultVersion && snapshot.CommandResultVersion != pendingWaitResultVersion))
            {
                // A rejected command need not change the row's WaitTime, so SyncNodes alone cannot acknowledge
                // the submission. Do not replace a later selection or an edit that has not been submitted.
                if (SelectedNode?.Index == pendingWaitNodeIndex.Value
                    && string.Equals(snapshot.SelectedPathId, pendingWaitPathId, StringComparison.Ordinal)
                    && (pendingWaitOperation == null || SelectedWaitRawCode != pendingWaitTime)
                    && IsPendingWaitSubmissionCurrent())
                    SyncWaitTimeFromSelectedNode();
                pendingWaitNodeIndex = null;
                pendingWaitOperation = null;
                pendingWaitSubmission = null;
            }
            if (snapshot.CommandResultVersion == commandResultVersion)
                return;

            commandResultVersion = snapshot.CommandResultVersion;
            if (!string.IsNullOrWhiteSpace(snapshot.CommandResultMessage))
                SetStatusMessage(snapshot.CommandResultMessage, snapshot.CommandResultIsWarning);
        }

        private bool IsSelectedCapabilityNode()
        {
            return SelectedNode != null && SelectedNode.Index == selectedNodeCapabilityIndex;
        }

        private void ApplyBlockedSaveFeedback(TrainPathSnapshot snapshot)
        {
            if (snapshot.BlockedSaveFeedbackVersion == blockedSaveFeedbackVersion)
                return;

            blockedSaveFeedbackVersion = snapshot.BlockedSaveFeedbackVersion;
            if (string.IsNullOrWhiteSpace(snapshot.BlockedSaveMessage))
            {
                if (string.Equals(StatusMessage, blockedSaveStatusMessage, StringComparison.Ordinal))
                    SetStatusMessage(string.Empty, false);
                blockedSaveStatusMessage = null;
                return;
            }

            blockedSaveStatusMessage = snapshot.BlockedSaveMessage;
            SetStatusMessage(snapshot.BlockedSaveMessage, true);
            RestoreDiagnosticSelection(null);
            if (snapshot.BlockedSaveDiagnostic is TrainPathDiagnosticRow diagnostic)
            {
                RestoreNodeSelection(diagnostic.NodeIndex >= 0 ? diagnostic.NodeIndex : diagnostic.FromNodeIndex);
                ActivateDiagnostic(Diagnostics.FirstOrDefault(item => item.Code == diagnostic.Code
                    && item.NodeIndex == diagnostic.NodeIndex
                    && item.FromNodeIndex == diagnostic.FromNodeIndex
                    && item.ToNodeIndex == diagnostic.ToNodeIndex));
            }
            SelectedTabIndex = IssuesTabIndex;
        }

        private void SyncDiagnostics(ImmutableArray<TrainPathDiagnosticRow> rows, bool samePath)
        {
            if (rows.IsDefault)
                rows = ImmutableArray<TrainPathDiagnosticRow>.Empty;

            // Rows are reused by position, but the selected issue must not silently become a different target.
            (PathRouteDiagnosticCode Code, int Node, int From, int To)? selectedTarget = samePath && SelectedDiagnostic is { } selected
                ? (selected.Code, selected.NodeIndex, selected.FromNodeIndex, selected.ToNodeIndex) : null;
            bool previousSuppression = suppressSelectionCommand;
            suppressSelectionCommand = true;
            try
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    if (i < Diagnostics.Count)
                        Diagnostics[i].Update(rows[i]);
                    else
                        Diagnostics.Add(new TrainPathDiagnosticItemViewModel(rows[i]));
                }

                for (int i = Diagnostics.Count - 1; i >= rows.Length; i--)
                    Diagnostics.RemoveAt(i);
                SelectedDiagnostic = selectedTarget.HasValue
                    ? Diagnostics.FirstOrDefault(item => (item.Code, item.NodeIndex, item.FromNodeIndex, item.ToNodeIndex) == selectedTarget.Value)
                    : null;
                RepairDiagnosticCommand.RaiseCanExecuteChanged();
            }
            finally
            {
                suppressSelectionCommand = previousSuppression;
            }
        }

        private void RestoreDiagnosticSelection(TrainPathDiagnosticItemViewModel diagnostic)
        {
            suppressSelectionCommand = true;
            try
            {
                SelectedDiagnostic = diagnostic;
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private void NavigateToRouteCandidates(TrainPathDiagnosticItemViewModel diagnostic)
        {
            TrainPathRouteCandidateItemViewModel candidate = RouteCandidates.FirstOrDefault(item =>
                item.FromNodeIndex == diagnostic.FromNodeIndex && item.ToNodeIndex == diagnostic.ToNodeIndex);
            if (candidate == null)
            {
                SetStatusMessage($"No route candidates are available for {diagnostic.Target}.", true);
                return;
            }

            inspectedCandidateFromNodeIndex = diagnostic.FromNodeIndex;
            inspectedCandidateToNodeIndex = diagnostic.ToNodeIndex;
            SelectedTabIndex = EditorTabIndex;
            UpdateVisibleRouteCandidates();
            ActivateRouteCandidate(candidate);
        }

        private void ApplyPresentationSnapshot(TrainPathSnapshot snapshot)
        {
            bool newWorkflow = snapshot.HasPendingAmbiguousSpanCommit && !presentationSnapshot.HasPendingAmbiguousSpanCommit
                || snapshot.HasPendingPassingBranchCandidate && !presentationSnapshot.HasPendingPassingBranchCandidate
                || snapshot.PlacementMode != PathEditorPlacementMode.None && snapshot.PlacementMode != presentationSnapshot.PlacementMode
                || snapshot.IsBuildingRoute && !presentationSnapshot.IsBuildingRoute
                || snapshot.PassingBranchPhase != PassingBranchAuthoringPhase.Idle && snapshot.PassingBranchPhase != presentationSnapshot.PassingBranchPhase;
            bool changedPath = !string.Equals(snapshot.SelectedPathId, presentationSnapshot.SelectedPathId, StringComparison.Ordinal);

            if (changedPath || presentationSnapshot.HasPendingAmbiguousSpanCommit && !snapshot.HasPendingAmbiguousSpanCommit
                || presentationSnapshot.HasPendingPassingBranchCandidate && !snapshot.HasPendingPassingBranchCandidate)
            {
                inspectedCandidateFromNodeIndex = null;
                inspectedCandidateToNodeIndex = null;
            }

            hasPendingAmbiguousSpanCommit = snapshot.HasPendingAmbiguousSpanCommit;
            
            bool previewChanged = changedPath || newWorkflow
                || snapshot.PreviewedRouteCandidateFromNodeIndex != presentationSnapshot.PreviewedRouteCandidateFromNodeIndex
                || snapshot.PreviewedRouteCandidateIndex != presentationSnapshot.PreviewedRouteCandidateIndex;
            if (previewChanged && snapshot.PreviewedRouteCandidateIndex >= 0)
            {
                TrainPathRouteCandidateItemViewModel preview = RouteCandidates.FirstOrDefault(item => item.FromNodeIndex == snapshot.PreviewedRouteCandidateFromNodeIndex
                    && item.CandidateIndex == snapshot.PreviewedRouteCandidateIndex);

                if (preview != null)
                {
                    inspectedCandidateFromNodeIndex = preview.FromNodeIndex;
                    inspectedCandidateToNodeIndex = preview.ToNodeIndex;
                }
                RestoreRouteCandidateSelection(preview);
            }
            else if (previewChanged)
            {
                RestoreRouteCandidateSelection(null);
            }

            if (newWorkflow)
                SelectedTabIndex = EditorTabIndex;

            presentationSnapshot = snapshot;
            OnPropertyChanged(nameof(HasPendingAmbiguousSpanCommit));
        }

        private void UpdateVisibleRouteCandidates()
        {
            if (inspectedCandidateFromNodeIndex.HasValue && !RouteCandidates.Any(item =>
                item.FromNodeIndex == inspectedCandidateFromNodeIndex && item.ToNodeIndex == inspectedCandidateToNodeIndex))
            {
                inspectedCandidateFromNodeIndex = null;
                inspectedCandidateToNodeIndex = null;
            }

            TrainPathRouteCandidateItemViewModel first = RouteCandidates.FirstOrDefault();
            int? from = inspectedCandidateFromNodeIndex;
            int? to = inspectedCandidateToNodeIndex;
            
            if ((HasPendingAmbiguousSpanCommit || HasPendingPassingBranchCandidate) && !RouteCandidates.Any(item => item.FromNodeIndex == from && item.ToNodeIndex == to))
            {
                from = first?.FromNodeIndex;
                to = first?.ToNodeIndex;
            }
            
            TrainPathRouteCandidateItemViewModel[] visible = RouteCandidates.Where(item => item.FromNodeIndex == from && item.ToNodeIndex == to).ToArray();
            
            suppressSelectionCommand = true;
            try
            {
                TrainPathRouteCandidateItemViewModel[] spans = RouteCandidates
                    .GroupBy(item => (item.FromNodeIndex, item.ToNodeIndex)).Select(group => group.First()).ToArray();
                for (int i = 0; i < spans.Length; i++)
                {
                    if (i >= CandidateSpans.Count)
                        CandidateSpans.Add(spans[i]);
                    else if (CandidateSpans[i] != spans[i])
                        CandidateSpans[i] = spans[i];
                }
                while (CandidateSpans.Count > spans.Length)
                    CandidateSpans.RemoveAt(CandidateSpans.Count - 1);

                if (!VisibleRouteCandidates.SequenceEqual(visible))
                {
                    VisibleRouteCandidates.Clear();
                    foreach (TrainPathRouteCandidateItemViewModel item in visible)
                        VisibleRouteCandidates.Add(item);
                }
                OnPropertyChanged(nameof(SelectedCandidateSpan));
            }
            finally
            {
                suppressSelectionCommand = false;
            }

            OnPropertyChanged(nameof(IsCandidatePanelVisible));
            OnPropertyChanged(nameof(IsIdlePanelVisible));
            OnPropertyChanged(nameof(IsPlacementPanelVisible));
            OnPropertyChanged(nameof(IsBuildingPanelVisible));
            OnPropertyChanged(nameof(IsRejoinPanelVisible));
            OnPropertyChanged(nameof(IsPassingViaPanelVisible));
            AcceptRouteCandidateCommand.RaiseCanExecuteChanged();
            CancelPathInteractionCommand.RaiseCanExecuteChanged();
        }

        private void CancelPathInteraction()
        {
            if (CanCancelPathInteraction)
                toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CancelPathInteraction());
            else if (HasPendingPassingBranchCandidate)
                toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CancelPassingBranch());
            else
                toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.ClearRouteCandidatePreview());

            inspectedCandidateFromNodeIndex = null;
            inspectedCandidateToNodeIndex = null;
            RestoreRouteCandidateSelection(null);
            UpdateVisibleRouteCandidates();
        }

        private void RepairDiagnostic()
        {
            TrainPathDiagnosticItemViewModel diagnostic = SelectedDiagnostic;

            if (diagnostic?.CanRepair != true)
                return;

            int nodeIndex = diagnostic.NodeIndex;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.RepairDiagnosticNode(nodeIndex));
        }

        private void MoveSelectedNode()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.BeginMoveNode(nodeIndex));
        }

        private void RepairSelectedNode()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.RepairSelectedNode(nodeIndex));
        }

        private void ClearWaitPoint()
        {
            if (!CanClearSelectedWaitPoint)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.ClearWaitPoint(nodeIndex));
        }

        private void ApplySelectedWaitOperation()
        {
            string failure = null;
            if (!CanApplySelectedWaitOperation
                || !TryBuildSelectedWaitOperation(out PathNodeWaitInfo operation, out failure))
            {
                SetStatusMessage(string.IsNullOrWhiteSpace(failure)
                    ? CatalogManager.Catalog.GetString("The selected advanced wait operation has invalid parameters.")
                    : failure, true);
                return;
            }

            SubmitWaitOperation(operation);
        }

        internal bool CommitWaitDraft(bool invalidCell, bool singleBlast)
        {
            if (IsClearWaitDraft)
            {
                if (!CanSelectNoWaitPoint)
                    return false;

                ClearWaitDraftError();
                int? currentWait = pendingWaitNodeIndex == SelectedNode.Index ? pendingWaitTime : SelectedWaitRawCode;
                if (currentWait.HasValue)
                {
                    TrackSubmittedWaitCommand(null);
                    int nodeIndex = SelectedNode.Index;
                    pendingWaitSubmission = ExecuteInlineInput(bridge => bridge.ClearWaitPoint(nodeIndex));
                }
                return true;
            }

            if (!CanEditWaitOperation)
                return false;

            if (invalidCell || singleBlast && SelectedHornSeconds == 11
                || !TryBuildSelectedWaitOperation(out PathNodeWaitInfo operation, out _))
            {
                Catalog catalog = CatalogManager.Catalog;
                waitDraftError = SelectedWaitOperationType switch
                {
                    WaitOperationType.BasicWait => catalog.GetString("Enter a wait duration from 1 to 29,999 seconds, or choose No wait point."),
                    WaitOperationType.WaitUntil => catalog.GetString("Enter an hour from 0 to 23 and a minute from 0 to 59."),
                    WaitOperationType.Uncouple => catalog.GetString("Enter 1 to 99 cars and a wait from 0 to 99 seconds."),
                    WaitOperationType.Horn => catalog.GetString("Enter a horn duration from 1 to 10 seconds for a single blast."),
                    _ => catalog.GetString("Choose a supported wait operation."),
                };
                SetStatusMessage(waitDraftError, true);
                return false;
            }

            ClearWaitDraftError();
            int? currentCode = pendingWaitNodeIndex == SelectedNode.Index ? pendingWaitTime : SelectedWaitRawCode;
            if (PathWaitOperationCodec.GetMstsWaitCode(operation) != currentCode)
                SubmitWaitOperation(operation);
            return true;
        }

        private string waitDraftError;

        private void ClearWaitDraftError()
        {
            if (waitDraftError != null && StatusMessage == waitDraftError)
                SetStatusMessage(string.Empty, false);
            waitDraftError = null;
        }

        internal void CancelWaitDraft()
        {
            ClearWaitDraftError();
            // Until the game owner acknowledges the edit, the submitted value is newer than the displayed row.
            if (pendingWaitNodeIndex == SelectedNode?.Index && pendingWaitNodeIndex.HasValue)
                SyncWaitTime(pendingWaitTime);
            else
                SyncWaitTimeFromSelectedNode();
        }

        private void SubmitWaitOperation(PathNodeWaitInfo operation)
        {
            TrackSubmittedWaitOperation(operation);
            int nodeIndex = SelectedNode.Index;
            pendingWaitSubmission = ExecuteInlineInput(bridge => bridge.SetWaitOperation(nodeIndex, operation));
        }

        private void ToggleReversalPoint()
        {
            if (!CanToggleSelectedReversalPoint)
                return;

            int nodeIndex = SelectedNode.Index;
            if (SelectedNode.HasReversalPoint)
            {
                toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.ClearReversalPoint(nodeIndex));
                return;
            }

            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.SetReversalPoint(nodeIndex));
        }

        private void AddViaPoint()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.BeginViaPointPlacement(nodeIndex));
        }

        private void RemoveViaPoint()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.RemoveViaPoint(nodeIndex));
        }

        private void BeginPassingBranch()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.BeginPassingBranch(nodeIndex));
        }

        private void CompletePassingBranch()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.CompletePassingBranch(nodeIndex));
        }

        private void RemovePassingBranch()
        {
            if (SelectedNode == null)
                return;

            int nodeIndex = SelectedNode.Index;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.RemovePassingBranch(nodeIndex));
        }

        // Runs the forced 'validate all paths' bridge.
        // being thrown from the ICommand handler so a validation failure never crashes the UI thread.
        private async void ValidateAllPaths()
        {
            try
            {
                SetStatusMessage("Validating paths...", false);
                bool validationRan = await toolWindow.ValidateAllPaths().ConfigureAwait(true);
                SetStatusMessage(validationRan ? "Path validation complete." : "Path validation is unavailable until a route is loaded.", !validationRan);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                SetStatusMessage($"Path validation failed: {ex.Message}", true);
            }
        }

        private void SyncRouteCandidates(ImmutableArray<TrainPathRouteCandidateRow> rows)
        {
            if (rows.IsDefault)
                rows = ImmutableArray<TrainPathRouteCandidateRow>.Empty;

            // Preserve the bound selection across the in-place sync without re-triggering a map preview.
            TrainPathRouteCandidateItemViewModel selected = SelectedRouteCandidate;
            for (int i = 0; i < rows.Length; i++)
            {
                if (i < RouteCandidates.Count)
                    RouteCandidates[i].Update(rows[i]);
                else
                    RouteCandidates.Add(new TrainPathRouteCandidateItemViewModel(rows[i]));
            }

            for (int i = RouteCandidates.Count - 1; i >= rows.Length; i--)
                RouteCandidates.RemoveAt(i);

            if (selected != null && !RouteCandidates.Contains(selected))
                RestoreRouteCandidateSelection(null);
        }

        private void RestoreRouteCandidateSelection(TrainPathRouteCandidateItemViewModel candidate)
        {
            suppressSelectionCommand = true;
            try
            {
                SelectedRouteCandidate = candidate;
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private void AcceptRouteCandidate()
        {
            TrainPathRouteCandidateItemViewModel candidate = SelectedRouteCandidate;
            if (candidate == null)
                return;

            int fromNodeIndex = candidate.FromNodeIndex;
            int candidateIndex = candidate.CandidateIndex;
            toolWindow.ExecuteDisplayedPathCommand(presentationSnapshot, bridge => bridge.AcceptRouteCandidate(fromNodeIndex, candidateIndex));
            RestoreRouteCandidateSelection(null);
        }

        private void SetStatusMessage(string message, bool isWarning)
        {
            StatusMessage = message;
            StatusMessageIsWarning = isWarning;
        }

        private static bool IsMoveGuidanceMessage(string message)
        {
            return message?.StartsWith("Select a new track location", StringComparison.Ordinal) == true
                || message?.StartsWith("Select a track location", StringComparison.Ordinal) == true;
        }

        private void SyncPaths(ImmutableArray<TrainPathListRow> rows)
        {
            // Preserve the bound selection across the in-place sync.
            string selectedId = SelectedPath?.Id;
            for (int i = 0; i < rows.Length; i++)
            {
                TrainPathListRow row = rows[i];
                if (i < Paths.Count)
                    Paths[i].Update(row.Id, row.Name, row.ValidationState, row.HasUnsavedChanges);
                else
                    Paths.Add(new TrainPathListItemViewModel(row.Id, row.Name, row.ValidationState, row.HasUnsavedChanges));
            }

            for (int i = Paths.Count - 1; i >= rows.Length; i--)
                Paths.RemoveAt(i);

            ApplyPathFilter();

            if (selectedId != null && (SelectedPath == null || !string.Equals(SelectedPath.Id, selectedId, StringComparison.Ordinal)))
                RestorePathSelection(selectedId);
        }

        private void SyncNodes(ImmutableArray<TrainPathNodeRow> rows, int selectedIndex)
        {
            int? previousSelectedWaitTime = SelectedNode?.WaitTime;

            for (int i = 0; i < rows.Length; i++)
            {
                TrainPathNodeRow row = rows[i];
                if (i < Nodes.Count)
                    Nodes[i].Update(row);
                else
                    Nodes.Add(new TrainPathNodeItemViewModel(row));
            }

            for (int i = Nodes.Count - 1; i >= rows.Length; i--)
                Nodes.RemoveAt(i);

            // While a user pick is still propagating to the bridge, the snapshot's selectedIndex lags behind
            // (it still reports the previous node). Ignore snapshots that disagree with the pending target so
            // the list does not flicker back to the old node and then forward again. Clear the pending marker
            // once the bridge has caught up to it.
            if (pendingSelectedNodeIndex.HasValue)
            {
                if (selectedIndex == pendingSelectedNodeIndex.Value)
                    pendingSelectedNodeIndex = null;
                else
                    return;
            }

            if (selectedIndex >= 0)
            {
                if (SelectedNode == null || SelectedNode.Index != selectedIndex)
                    RestoreNodeSelection(selectedIndex);
                else if (SelectedNode.WaitTime != previousSelectedWaitTime)
                {
                    if (pendingWaitOperation != null && pendingWaitNodeIndex == selectedIndex && pendingWaitTime == SelectedNode.WaitTime
                        && string.Equals(pendingWaitPathId, snapshotSelectedPathId, StringComparison.Ordinal))
                        NotifyCommittedWaitChanged();
                    else
                        SyncWaitTimeFromSelectedNode();
                }
            }
            else if (SelectedNode != null)
            {
                RestoreNodeSelection(-1);
            }
        }

        private void ApplyPathFilter()
        {
            foreach (TrainPathListItemViewModel path in Paths)
                path.IsVisible = string.IsNullOrEmpty(searchText) || (path.Name?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        private void UpdateSelectedPathFromSnapshot()
        {
            suppressSelectionCommand = true;
            try
            {
                SelectedPath = snapshotSelectedPathId == null
                    ? null
                    : Paths.FirstOrDefault(p => string.Equals(p.Id, snapshotSelectedPathId, StringComparison.Ordinal));
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private void RestorePathSelection(string pathId)
        {
            suppressSelectionCommand = true;
            try
            {
                SelectedPath = Paths.FirstOrDefault(p => string.Equals(p.Id, pathId, StringComparison.Ordinal));
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private void RestoreNodeSelection(int index)
        {
            suppressSelectionCommand = true;
            try
            {
                pendingWaitNodeIndex = null;
                pendingWaitOperation = null;
                pendingWaitSubmission = null;
                SelectedNode = Nodes.FirstOrDefault(n => n.Index == index);
                SyncWaitTimeFromSelectedNode();
                UpdateSelectedNodeDetailRows();
            }
            finally
            {
                suppressSelectionCommand = false;
            }
        }

        private void SyncWaitTimeFromSelectedNode()
            => SyncWaitTime(SelectedNode?.WaitTime);

        private void SyncWaitTime(int? waitCode)
        {
            suppressWaitTimeCommand = true;
            suppressWaitOperationCommand = true;
            try
            {
                SelectedNodeWaitTime = waitCode;
                SyncWaitOperationFromSelectedNode(waitCode);
            }
            finally
            {
                suppressWaitOperationCommand = false;
                suppressWaitTimeCommand = false;
            }
        }

        private void SyncWaitOperationFromSelectedNode(int? rawCode)
        {
            PathNodeWaitInfo operation = rawCode.HasValue ? PathWaitOperationCodec.FromMstsWaitTime(rawCode.Value) : null;
            WaitOperationType type = operation?.WaitOperation ?? WaitOperationType.None;
            SelectedWaitOperationOption = WaitOperationOptions.First(option => option.OperationType == type);
            SelectedWaitUntilHour = type == WaitOperationType.WaitUntil ? operation.TimeOfDay.Hours : null;
            SelectedWaitUntilMinute = type == WaitOperationType.WaitUntil ? operation.TimeOfDay.Minutes : null;
            SelectedUncoupleCarCount = type == WaitOperationType.Uncouple ? operation.CarCount : null;
            SelectedWaitOperationSeconds = type == WaitOperationType.Uncouple ? (int)operation.Duration.TotalSeconds : null;
            SelectedUncoupleKeepRear = operation?.KeepRear == true;
            SelectedHornSeconds = type == WaitOperationType.Horn ? (int)operation.Duration.TotalSeconds : null;
            NotifyCommittedWaitChanged();
        }

        private void NotifyCommittedWaitChanged()
        {
            OnPropertyChanged(nameof(SelectedWaitRawCode));
            OnPropertyChanged(nameof(SelectedWaitRawCodeDescription));
            OnPropertyChanged(nameof(ReadOnlyWaitOperationSummary));
            OnPropertyChanged(nameof(CanEditWaitOperation));
            OnPropertyChanged(nameof(CanSelectNoWaitPoint));
            OnPropertyChanged(nameof(CanSelectWaitOperation));
        }

        private void UpdateSelectedNodeDetailRows()
        {
            Catalog catalog = CatalogManager.Catalog;
            DebugToolWindowRowViewModel.Sync(SelectedNodeDetailRows,
            [
                new ToolWindowRow { Name = catalog.GetString("Index"), Value = selectedNode?.Index.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty },
                new ToolWindowRow { Name = catalog.GetString("Type"), Value = selectedNode?.NodeType.ToString() ?? string.Empty },
                new ToolWindowRow { Name = catalog.GetString("Validation"), Value = selectedNode?.Validation ?? string.Empty, Bold = selectedNode?.Valid == false },
            ]);
            DebugToolWindowRowViewModel.Sync(SelectedNodeTechnicalRows,
            [
                new ToolWindowRow { Name = catalog.GetString("Track Node"), Value = selectedNode?.TrackNodeIndex.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty },
                new ToolWindowRow { Name = catalog.GetString("Next Main"), Value = selectedNode?.NextMainNode.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty },
                new ToolWindowRow { Name = catalog.GetString("Next Siding"), Value = selectedNode?.NextSidingNode.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty },
                new ToolWindowRow { Name = catalog.GetString("Nearest Track Node"), Value = selectedNode?.NearestTrackNodeIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty },
                new ToolWindowRow { Name = catalog.GetString("Nearest Track Section"), Value = FormatNearestTrackSection(selectedNode?.NearestTrackSectionIndex, selectedNode?.NearestTrackDistanceMeters) },
            ]);
        }

        private static string FormatNearestTrackSection(int? sectionIndex, double? distanceMeters)
        {
            return !sectionIndex.HasValue
                ? string.Empty
                : distanceMeters.HasValue
                ? FormattableString.Invariant($"{sectionIndex.Value} ({distanceMeters.Value:0.###} m)")
                : sectionIndex.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
