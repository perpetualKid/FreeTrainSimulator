using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;

using GetText;

namespace FreeTrainSimulator.Toolbox.Views
{
    /// <summary>
    /// Designable view for the Path Editor dockable tool window.
    /// Its DataContext is supplied by the shell as a <see cref="ViewModels.TrainPathToolWindowViewModel"/>, so
    /// all bindings are relative to that view model.
    /// </summary>
    internal sealed partial class TrainPathToolView : UserControl, IDisposable
    {
        public TrainPathToolView()
        {
            InitializeComponent();
            RefreshLocalization();
            AddHandler(Button.ClickEvent, new RoutedEventHandler(EditorAction_PreviewClick), true);
            PreviewMouseDown += EditorAction_PreviewMouseDown;
            PreviewKeyDown += EditorAction_PreviewKeyDown;
            AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(Editor_GotKeyboardFocus), true);
            AddHandler(Keyboard.LostKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(Editor_LostKeyboardFocus), true);
            DataContextChanged += (_, _) => CloseNodeActions();
            Unloaded += (_, _) => Dispose();
        }

        private void PathList_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is not ListView list || e.NewSize.Height <= 0 || e.NewSize.Height >= e.PreviousSize.Height)
                return;

            // Let the scrolling viewport finish arranging before asking it to reveal the selection.
            _ = list.Dispatcher.InvokeAsync(() =>
            {
                if (list.IsLoaded && list.IsVisible && list.SelectedItem is { } selected
                    && selected is not TrainPathListItemViewModel { IsVisible: false })
                    list.ScrollIntoView(selected);
            }, DispatcherPriority.Loaded);
        }

        internal void RefreshLocalization()
        {
            Catalog catalog = CatalogManager.Catalog;
            AutomationProperties.SetName(PathEditorToolbar, catalog.GetString("Path Editor"));
            AutomationProperties.SetName(NewPathButton, catalog.GetString("New path"));
            AutomationProperties.SetName(SavePathButton, catalog.GetString("Save path"));
            AutomationProperties.SetName(UndoPathButton, catalog.GetString("Undo"));
            AutomationProperties.SetName(RedoPathButton, catalog.GetString("Redo"));
            string pathActions = catalog.GetString("Path actions");
            AutomationProperties.SetName(PathActionsMenuItem, pathActions);
            PathActionsMenuItem.Header = pathActions + " \u25BE";
            ReResolvePathMenuItem.Header = catalog.GetString("Re-resolve path");
            ValidateAllPathsMenuItem.Header = catalog.GetString("Validate all paths");
            CancelNewPathMenuItem.Header = catalog.GetString("Cancel new path");

            PathsTab.Header = catalog.GetString("Paths");
            EditorTab.Header = catalog.GetString("Editor");
            PathDetailsHeading.Text = catalog.GetString("Path Details");
            PathPropertyHeader.Content = NodePropertyHeader.Content = catalog.GetString("Property");
            PathValueHeader.Content = NodeValueHeader.Content = catalog.GetString("Value");
            PathMetadataExpander.Header = catalog.GetString("Metadata");
            PathSummaryExpander.Header = catalog.GetString("Summary");
            PathNameRow.Header = catalog.GetString("Name");
            PathStartRow.Header = catalog.GetString("Start");
            PathEndRow.Header = catalog.GetString("End");
            PlayerPathRow.Header = catalog.GetString("Player Path");
            AutomationProperties.SetName(PathNameEditor, catalog.GetString("Path name"));
            AutomationProperties.SetName(PathStartEditor, catalog.GetString("Path start"));
            AutomationProperties.SetName(PathEndEditor, catalog.GetString("Path end"));
            AutomationProperties.SetName(PlayerPathEditor, (string)PlayerPathRow.Header);
            NodeDetailsExpander.Header = catalog.GetString("Node details");
            NodePropertiesHeading.Text = catalog.GetString("Node properties");
            WaitOperationHeading.Text = catalog.GetString("Wait operation");
            ReadOnlyWaitOperationRow.Header = catalog.GetString("Stored operation");
            WaitOperationTypeRow.Header = catalog.GetString("Operation type");
            WaitDurationRow.Header = UncoupleWaitRow.Header = catalog.GetString("Wait (seconds)");
            WaitUntilRow.Header = catalog.GetString("Wait until (HH:MM)");
            CarsToKeepRow.Header = catalog.GetString("Cars to keep");
            KeepRearRow.Header = catalog.GetString("Keep rear");
            HornDurationRow.Header = catalog.GetString("Horn duration (seconds)");
            HornPatternRow.Header = catalog.GetString("Horn pattern");
            HornSingleBlast.Content = catalog.GetString("Single blast");
            HornAmericanSequence.Content = catalog.GetString("American sequence");
            KeepRearNo.Content = catalog.GetString("No");
            KeepRearYes.Content = catalog.GetString("Yes");
            TechnicalNodeDetailsExpander.Header = catalog.GetString("Technical details");
            string resizeNodeDetails = catalog.GetString("Resize node list and details");
            AutomationProperties.SetName(NodeDetailsSplitter, resizeNodeDetails);
            NodeDetailsSplitter.ToolTip = resizeNodeDetails;
            NoPathIssuesText.Text = catalog.GetString("No issues to show.");
            AutomationProperties.SetName(DiagnosticList, catalog.GetString("Path issues"));
            ShowRouteCandidatesButton.Content = catalog.GetString("Show route candidates");
            SetStartButton.Content = catalog.GetString("Set start");
            SetEndButton.Content = catalog.GetString("Set end");
            ContinuePathButton.Content = catalog.GetString("Continue path");
            string nodeActions = catalog.GetString("Node actions");
            AutomationProperties.SetName(NodeActionsMenuItem, nodeActions);
            NodeActionsMenuItem.Header = nodeActions + " \u25BE";

            CombinationInstructions.Text = catalog.GetString("Choose path orientation - selecting a candidate previews it.");
            AcceptPathCombinationButton.Content = catalog.GetString("Accept orientation");
            PlacementInstructions.Text = catalog.GetString("Choose a track location on the map, then confirm placement.");
            ConfirmPlacementButton.Content = catalog.GetString("Confirm placement");
            BuildInstructions.Text = catalog.GetString("Choose a track location to add a route point, or finish at the last committed point.");
            AddRoutePointButton.Content = catalog.GetString("Add route point");
            FinishPathButton.Content = catalog.GetString("Finish path");
            RejoinInstructions.Text = catalog.GetString("Select a later main-path node to rejoin the passing branch.");
            RejoinAtSelectedNodeButton.Content = catalog.GetString("Rejoin at selected node");
            RejoinWithPassingViaButton.Content = catalog.GetString("Rejoin with one passing via");
            PassingViaInstructions.Text = catalog.GetString("Choose one passing via on the track. Confirm its preview before selecting any ambiguous route legs.");
            ConfirmPassingViaButton.Content = catalog.GetString("Confirm passing via");
            CandidateInstructions.Text = catalog.GetString("Choose route — selecting a candidate previews it.");
            AutomationProperties.SetName(CandidateSpanSelector, catalog.GetString("Route span"));
            AcceptCandidateButton.Content = catalog.GetString("Accept candidate");

            string cancel = catalog.GetString("Cancel");
            CancelPathCombinationButton.Content = cancel;
            CancelPlacementButton.Content = cancel;
            CancelBuildButton.Content = cancel;
            CancelRejoinButton.Content = cancel;
            CancelPassingViaButton.Content = cancel;
            CancelCandidateButton.Content = cancel;
        }

        private const double MinimumExpandedRowHeight = 56;
        private const double DefaultExpandedNodeListHeight = 86; // Column headers and about three single-line rows.
        private GridLength expandedNodeListHeight = new GridLength(DefaultExpandedNodeListHeight);
        private int? waitEditorNodeIndex;
        private TrainPathSnapshot waitEditorSnapshot;
        private TrainPathToolWindowViewModel waitEditorViewModel;
        private WaitOperationType? invalidWaitDraftType;
        private TextBox metadataEditor;
        private TrainPathSnapshot metadataEditorSnapshot;
        private TrainPathToolWindowViewModel metadataEditorViewModel;
        private UIElement focusedEditorElement;
        private ItemsControl nodeActionsMenu;
        private long nodeActionsGeneration;
        private CancellationTokenSource nodeActionsCancellation;

        /// <summary>
        /// Releases the current node-menu resources without preventing the view from being loaded again.
        /// </summary>
        public void Dispose()
        {
            CloseNodeActions();
            GC.SuppressFinalize(this);
        }

        private void Editor_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ReleaseFocusedEditorElement();
            if (e.NewFocus is UIElement element)
            {
                focusedEditorElement = element;
                element.IsVisibleChanged += FocusedEditorElement_AvailabilityChanged;
                element.IsEnabledChanged += FocusedEditorElement_AvailabilityChanged;
            }
        }

        private void Editor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (e.OldFocus == focusedEditorElement)
                ReleaseFocusedEditorElement();
        }

        private void ReleaseFocusedEditorElement()
        {
            if (focusedEditorElement == null)
                return;

            focusedEditorElement.IsVisibleChanged -= FocusedEditorElement_AvailabilityChanged;
            focusedEditorElement.IsEnabledChanged -= FocusedEditorElement_AvailabilityChanged;
            focusedEditorElement = null;
        }

        private void FocusedEditorElement_AvailabilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not UIElement element || element.IsVisible && element.IsEnabled)
                return;

            ReleaseFocusedEditorElement();

            if (PathEditorTabs.IsVisible && PathEditorTabs.IsEnabled)
                PathEditorTabs.Focus();
            else
                Keyboard.ClearFocus();
        }

        private void EditorAction_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
                return;
            if (IsComparisonControl(source))
                return;

            if (!IsWithinEditor(WaitOperationFields, source) && !IsWaitDropDownOpen)
                CommitWaitEditor();
            else if (IsWithinEditor(WaitOperationFields, source) && waitEditorSnapshot == null)
                CaptureWaitEditor();

            if (metadataEditor != null && !IsWithinEditor(metadataEditor, source))
                CommitMetadataEditor();
        }

        private static bool IsWithinEditor(DependencyObject editor, DependencyObject source)
        {
            for (DependencyObject current = source; current != null;)
            {
                if (current == editor)
                    return true;

                // Routed mouse events can originate from content elements such as Run.
                current = current switch
                {
                    ContentElement content => ContentOperations.GetParent(content)
                        ?? (content as FrameworkContentElement)?.Parent,
                    System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D
                        => System.Windows.Media.VisualTreeHelper.GetParent(current),
                    _ => LogicalTreeHelper.GetParent(current),
                };
            }

            return false;
        }

        private void EditorAction_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (IsComparisonControl(e.OriginalSource as DependencyObject))
                return;
            if (WaitOperationFields.IsKeyboardFocusWithin)
            {
                if (waitEditorSnapshot == null)
                    CaptureWaitEditor();
                if (IsWaitDropDownOpen)
                    return;
                if (e.Key == Key.Enter || e.Key == Key.Escape)
                {
                    FinishWaitEditor(e.Key == Key.Enter, e.Key == Key.Escape);
                    CaptureWaitEditor();
                    e.Handled = true;
                }
                return;
            }
            else if (e.Key == Key.Tab || e.Key == Key.Enter || e.Key == Key.Space && Keyboard.FocusedElement is not TextBox)
            {
                CommitWaitEditor();
                CommitMetadataEditor();
            }
        }

        private void EditorAction_PreviewClick(object sender, RoutedEventArgs e)
        {
            DependencyObject source = e.OriginalSource as DependencyObject;
            if (IsComparisonControl(source) || IsWithinEditor(WaitOperationFields, source))
                return;
            CommitPendingEdits();
        }

        internal void CommitPendingEdits()
        {
            CommitWaitEditor();
            CommitMetadataEditor();
        }

        private void WaitFields_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (waitEditorSnapshot == null)
                CaptureWaitEditor();
        }

        private void CaptureWaitEditor()
        {
            if (DataContext is TrainPathToolWindowViewModel viewModel)
            {
                waitEditorNodeIndex = viewModel.SelectedNode?.Index;
                waitEditorSnapshot = viewModel.DisplayedSnapshot;
                waitEditorViewModel = viewModel;
            }
        }

        private void WaitFields_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (IsWaitDropDownOpen)
                return;
            if (!IsWithinEditor(WaitOperationFields, e.NewFocus as DependencyObject))
                CommitWaitEditor();
        }

        private void CommitWaitEditor() => FinishWaitEditor(false, false);

        private bool IsWaitDropDownOpen => WaitOperationSelector.IsDropDownOpen || KeepRearEditor.IsDropDownOpen || HornPatternEditor.IsDropDownOpen;

        private BindingExpression[] GetWaitParameterBindings(TrainPathToolWindowViewModel model) => model.SelectedWaitOperationType switch
        {
            WaitOperationType.BasicWait => [WaitTimeEditor.GetBindingExpression(TextBox.TextProperty)],
            WaitOperationType.WaitUntil => [WaitHourEditor.GetBindingExpression(TextBox.TextProperty), WaitMinuteEditor.GetBindingExpression(TextBox.TextProperty)],
            WaitOperationType.Uncouple => [CarsToKeepEditor.GetBindingExpression(TextBox.TextProperty), UncoupleWaitEditor.GetBindingExpression(TextBox.TextProperty),
                KeepRearEditor.GetBindingExpression(ComboBox.SelectedIndexProperty)],
            WaitOperationType.Horn when HornPatternEditor.SelectedIndex == 1 => [HornPatternEditor.GetBindingExpression(ComboBox.SelectedIndexProperty)],
            WaitOperationType.Horn => [HornDurationEditor.GetBindingExpression(TextBox.TextProperty), HornPatternEditor.GetBindingExpression(ComboBox.SelectedIndexProperty)],
            _ => [],
        };

        private void FinishWaitEditor(bool acceptDefaults, bool cancel)
        {
            TrainPathToolWindowViewModel model = waitEditorViewModel;
            TrainPathSnapshot snapshot = waitEditorSnapshot;
            int? nodeIndex = waitEditorNodeIndex;
            waitEditorNodeIndex = null;
            waitEditorSnapshot = null;
            waitEditorViewModel = null;
            if (snapshot == null || !ReferenceEquals(model, DataContext))
            {
                invalidWaitDraftType = null;
                return;
            }

            BindingExpression[] bindings = GetWaitParameterBindings(model);
            if (!model.IsDisplayedPathCurrent(snapshot) || !nodeIndex.HasValue || nodeIndex != model.SelectedNode?.Index
                || !(model.IsClearWaitDraft ? model.CanSelectNoWaitPoint : model.CanEditWaitOperation))
            {
                foreach (BindingExpression binding in bindings)
                    binding?.UpdateTarget();
                invalidWaitDraftType = null;
                return;
            }

            if (cancel || !acceptDefaults && invalidWaitDraftType != model.SelectedWaitOperationType && !model.IsParameterlessWaitOperation && !model.IsClearWaitDraft
                && !bindings.Any(binding => binding?.IsDirty == true))
            {
                model.CancelWaitDraft();
                foreach (BindingExpression binding in bindings)
                    binding?.UpdateTarget();
                invalidWaitDraftType = null;
                return;
            }

            bool singleBlast = model.IsHornOperation && HornPatternEditor.SelectedIndex == 0;
            bool invalidCell = singleBlast && int.TryParse(HornDurationEditor.Text, out int duration) && duration == 11;
            if (!invalidCell)
            {
                foreach (BindingExpression binding in bindings)
                    binding?.UpdateSource();
                invalidCell = bindings.Any(binding => binding?.HasError == true);
            }
            if (model.CommitWaitDraft(invalidCell, singleBlast))
            {
                invalidWaitDraftType = null;
                foreach (BindingExpression binding in bindings)
                    binding?.UpdateTarget();
            }
            else
            {
                invalidWaitDraftType = model.SelectedWaitOperationType;
            }
        }

        private void NodeActions_SubmenuOpened(object sender, RoutedEventArgs e)
        {
            if (sender is not MenuItem menu || e.Source != menu || DataContext is not TrainPathToolWindowViewModel viewModel)
                return;

            int nodeIndex = viewModel.SelectedNode?.Index ?? -1;
            TrainPathSnapshot displayed = viewModel.DisplayedSnapshot;
            CommitWaitEditor();
            CommitMetadataEditor();
            PopulateNodeActions(menu, viewModel, nodeIndex, displayed);
        }

        private void NodeActions_Closed(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, nodeActionsMenu) && ReferenceEquals(e.Source, sender))
            {
                nodeActionsGeneration++;
                nodeActionsMenu = null;
                CancelNodeActions();
            }
        }

        private void CloseNodeActions()
        {
            ItemsControl menu = nodeActionsMenu;
            nodeActionsMenu = null;
            nodeActionsGeneration++;
            CancelNodeActions();
            if (menu is ContextMenu contextMenu)
                contextMenu.IsOpen = false;
            else if (menu is MenuItem menuItem)
                menuItem.IsSubmenuOpen = false;
        }

        private void CancelNodeActions()
        {
            nodeActionsCancellation?.Cancel();
            nodeActionsCancellation?.Dispose();
            nodeActionsCancellation = null;
        }

        private bool IsNodeActionsCurrent(ItemsControl menu, TrainPathToolWindowViewModel viewModel, long generation)
            => generation == nodeActionsGeneration && ReferenceEquals(menu, nodeActionsMenu)
                && ReferenceEquals(DataContext, viewModel) && IsLoaded
                && ((menu is MenuItem menuItem && menuItem.IsSubmenuOpen) || (menu is ContextMenu contextMenu && contextMenu.IsOpen));

        private void PopulateNodeActions(ItemsControl menu, TrainPathToolWindowViewModel viewModel, int nodeIndex, TrainPathSnapshot displayed)
        {
            CancelNodeActions();
            nodeActionsCancellation = new CancellationTokenSource();
            CancellationToken cancellation = nodeActionsCancellation.Token;
            long generation = ++nodeActionsGeneration;
            nodeActionsMenu = menu;
            bool needsNodeSelection = menu is MenuItem && nodeIndex < 0;
            // Keep a child in the toolbar menu so WPF never changes it from a submenu to a leaf.
            menu.Items.Add(needsNodeSelection
                ? new MenuItem { Header = CatalogManager.Catalog.GetString("Select a node to see its actions."), IsEnabled = false }
                : new Separator());
            while (menu.Items.Count > 1)
                menu.Items.RemoveAt(0);
            if (needsNodeSelection)
                return;

            Task<TrainPathSnapshot> pending = viewModel.PendingInlineInput;
            if (pending != null)
            {
                _ = pending.WaitAsync(cancellation).ContinueWith(completion =>
                {
                    if (!completion.IsCompletedSuccessfully)
                        return;
                    // Always dispatch: ContextMenuOpening runs before IsOpen is set, even for an immediate acknowledgement.
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!IsNodeActionsCurrent(menu, viewModel, generation))
                            return;
                        if (!viewModel.ApplyInlineInputAcknowledgement(pending, displayed, completion.Result))
                        {
                            SetNodeActions(menu, viewModel, PathEditorMenuRequest.Empty);
                            return;
                        }
                        RequestEntries();
                    }));
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return;
            }
            RequestEntries();

            void RequestEntries()
            {
                PathEditorMenuRequest ownership = viewModel.NodeMenuOwnership;
                viewModel.RequestNodeMenu(ownership, nodeIndex, request => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!IsNodeActionsCurrent(menu, viewModel, generation))
                        return;

                    SetNodeActions(menu, viewModel, viewModel.IsNodeMenuOwnershipCurrent(ownership) ? request : PathEditorMenuRequest.Empty);
                })));
            }
        }

        private static void SetNodeActions(ItemsControl menu, TrainPathToolWindowViewModel viewModel, PathEditorMenuRequest request)
        {
            if (request.Items.IsEmpty)
            {
                if (menu is ContextMenu contextMenu)
                {
                    menu.Items.Clear();
                    contextMenu.IsOpen = false;
                }
                else if (menu is MenuItem menuItem)
                {
                    menuItem.IsSubmenuOpen = false;
                }
                return;
            }

            int previousCount = menu.Items.Count;
            foreach (MapContextMenuItem action in request.Items)
            {
                if (action.IsSeparator)
                {
                    menu.Items.Add(new Separator());
                    continue;
                }

                MenuItem item = new MenuItem() { Header = MainWindow.GetMapContextMenuCaption(action) };
                MapContextMenuItem capturedAction = action;
                item.Click += (_, _) => viewModel.ExecuteNodeAction(request, capturedAction);
                menu.Items.Add(item);
            }

            for (int i = 0; i < previousCount; i++)
                menu.Items.RemoveAt(0);
        }

        // The path/node/diagnostic/route-candidate lists bind SelectedItem OneWay and forward user picks here;
        // see ToolWindowSelection for why a TwoWay binding is unreliable in these hosted tool windows.
        private void SavedPathComparisonToggle_Click(object sender, RoutedEventArgs e)
        {
            if (sender is CheckBox checkBox && checkBox.DataContext is TrainPathListItemViewModel row && checkBox.IsChecked is bool selected
                && DataContext is TrainPathToolWindowViewModel viewModel)
                viewModel.SetSavedComparison(row, selected);
        }

        private void PathList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DataContext is TrainPathToolWindowViewModel viewModel && ToolWindowSelection.TryGetAddedItem(e, out TrainPathListItemViewModel item))
            {
                CommitWaitEditor();
                CommitMetadataEditor();
                viewModel.UserSelectPath(item);
            }
        }

        private void PathList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not ListView listView || DataContext is not TrainPathToolWindowViewModel viewModel)
                return;

            DependencyObject source = e.OriginalSource as DependencyObject;
            if (IsComparisonControl(source))
                return;
            ListViewItem row = ItemsControl.ContainerFromElement(listView, source) as ListViewItem;

            if (row?.IsSelected != true)
                return;

            e.Handled = true;
            CommitWaitEditor();
            CommitMetadataEditor();
            listView.SelectedItem = null;
            viewModel.UserSelectPath(null);
        }

        private static bool IsComparisonControl(DependencyObject source)
        {
            for (DependencyObject current = source; current != null;)
            {
                if (current is CheckBox checkBox && checkBox.Name == "SavedPathComparisonToggle")
                    return true;
                current = current switch
                {
                    ContentElement content => ContentOperations.GetParent(content) ?? (content as FrameworkContentElement)?.Parent,
                    System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D => System.Windows.Media.VisualTreeHelper.GetParent(current),
                    _ => LogicalTreeHelper.GetParent(current),
                };
            }
            return false;
        }

        private void PathList_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
        {
            // Right-click must not select/load a different path or trigger unsaved-edit confirmation.
            e.Handled = true;
        }

        private void PathList_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not ListView list || DataContext is not TrainPathToolWindowViewModel viewModel)
                return;

            list.ContextMenu.Items.Clear();
            ListViewItem row = ItemsControl.ContainerFromElement(list, e.OriginalSource as DependencyObject) as ListViewItem;

            if (row == null && e.CursorLeft < 0)
                row = list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) as ListViewItem;

            if (row?.DataContext is not TrainPathListItemViewModel path || !viewModel.IsActivePathActionTarget(path))
            {
                e.Handled = true;
                return;
            }

            CommitWaitEditor();
            CommitMetadataEditor();
            AddPathAction(list.ContextMenu, ReResolvePathMenuItem, viewModel, path);

            if (viewModel.CanCancelNewPath)
                AddPathAction(list.ContextMenu, CancelNewPathMenuItem, viewModel, path);

            list.ContextMenu.PlacementTarget = row;
        }

        private static void AddPathAction(ContextMenu menu, MenuItem source, TrainPathToolWindowViewModel viewModel, TrainPathListItemViewModel path)
        {
            ICommand command = source.Command;
            menu.Items.Add(new MenuItem
            {
                Header = source.Header,
                Command = new RelayCommand(_ =>
                {
                    if (viewModel.IsActivePathActionTarget(path) && command.CanExecute(null))
                        command.Execute(null);

                }, _ => viewModel.IsActivePathActionTarget(path) && command.CanExecute(null)),
            });
        }

        private void NodeList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not ListView listView || DataContext is not TrainPathToolWindowViewModel viewModel)
                return;

            ListViewItem row = ItemsControl.ContainerFromElement(listView, e.OriginalSource as DependencyObject) as ListViewItem;

            if (row?.IsSelected != true)
                return;

            e.Handled = true;
            CommitWaitEditor();
            listView.SelectedItem = null;
            viewModel.UserSelectNode(null);
        }

        private void NodeList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DataContext is TrainPathToolWindowViewModel viewModel && ToolWindowSelection.TryGetAddedItem(e, out TrainPathNodeItemViewModel item))
            {
                CommitWaitEditor();
                viewModel.UserSelectNode(item);
            }
        }

        private void DiagnosticList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!ToolWindowSelection.TryGetAddedItem(e, out TrainPathDiagnosticItemViewModel item))
                return;

            DiagnosticList.ScrollIntoView(item);
            if (DataContext is TrainPathToolWindowViewModel viewModel && item != viewModel.SelectedDiagnostic)
                viewModel.UserSelectDiagnostic(item);
        }

        private void DiagnosticList_Loaded(object sender, RoutedEventArgs e)
        {
            if (DiagnosticList.SelectedItem is { } issue)
                DiagnosticList.ScrollIntoView(issue);
        }

        private void NodeDetails_LayoutChanged(object sender, RoutedEventArgs e)
        {
            if (e.Source == NodeDetailsExpander)
                UpdateNodeDetailsHeight();
        }

        private void NodeDetails_VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateNodeDetailsHeight();

        private void NodeDetailsSpace_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateExpandedNodeListLimit();

        private void UpdateExpandedNodeListLimit()
        {
            if (NodeDetailsSplitter?.Visibility == Visibility.Visible)
            {
                PathNodesRow.MaxHeight = Math.Max(MinimumExpandedRowHeight,
                    EditorLayout.ActualHeight - EditorActionsRow.ActualHeight - NodeDetailsSplitter.Height - MinimumExpandedRowHeight);
            }
        }

        private void UpdateNodeDetailsHeight()
        {
            if (NodeDetailsExpander == null)
                return;

            bool expanded = NodeDetailsExpander.IsExpanded && NodeDetailsExpander.IsVisible;
            if (expanded == NodeDetailsRow.Height.IsStar)
                return;

            if (!expanded)
                expandedNodeListHeight = PathNodesRow.Height;

            PathNodesRow.MinHeight = NodeDetailsRow.MinHeight = expanded ? MinimumExpandedRowHeight : 0;
            NodeDetailsSplitter.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            PathNodesRow.Height = expanded ? expandedNodeListHeight : new GridLength(1, GridUnitType.Star);
            NodeDetailsRow.Height = expanded ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            if (expanded)
                UpdateExpandedNodeListLimit();
            else
                PathNodesRow.MaxHeight = double.PositiveInfinity;
        }

        private void RouteCandidateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DataContext is TrainPathToolWindowViewModel viewModel && ToolWindowSelection.TryGetAddedItem(e, out TrainPathRouteCandidateItemViewModel item))
                viewModel.UserSelectRouteCandidate(item);
        }

        private void CandidateSpan_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (DataContext is TrainPathToolWindowViewModel viewModel && ToolWindowSelection.TryGetAddedItem(e, out TrainPathRouteCandidateItemViewModel item))
                viewModel.UserSelectCandidateSpan(item);
        }

        private void PathNodes_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not ListView listView || DataContext is not TrainPathToolWindowViewModel viewModel)
                return;

            DependencyObject source = e.OriginalSource as DependencyObject;
            ListViewItem row = ItemsControl.ContainerFromElement(listView, source) as ListViewItem
                ?? listView.ItemContainerGenerator.ContainerFromItem(listView.SelectedItem) as ListViewItem;
            if (row?.DataContext is not TrainPathNodeItemViewModel node)
            {
                e.Handled = true;
                return;
            }

            TrainPathSnapshot displayed = viewModel.DisplayedSnapshot;
            int nodeIndex = node.Index;
            CommitWaitEditor();
            CommitMetadataEditor();
            listView.SelectedItem = node;
            viewModel.UserSelectNode(node);
            ContextMenu menu = listView.ContextMenu;
            PopulateNodeActions(menu, viewModel, nodeIndex, displayed);

            menu.PlacementTarget = row;
        }

        private void MetadataEditor_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is TextBox textBox && DataContext is TrainPathToolWindowViewModel viewModel)
            {
                metadataEditor = textBox;
                metadataEditorSnapshot = viewModel.DisplayedSnapshot;
                metadataEditorViewModel = viewModel;
            }
        }

        private void CommitMetadataEditor()
        {
            TextBox editor = metadataEditor;
            TrainPathSnapshot displayed = metadataEditorSnapshot;
            TrainPathToolWindowViewModel editingViewModel = metadataEditorViewModel;
            metadataEditor = null;
            metadataEditorSnapshot = null;
            metadataEditorViewModel = null;
            if (editor != null && DataContext is TrainPathToolWindowViewModel viewModel
                && ReferenceEquals(viewModel, editingViewModel) && viewModel.IsDisplayedPathCurrent(displayed))
            {
                editor.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                viewModel.CommitMetadata();
                if (editor.IsKeyboardFocusWithin)
                {
                    metadataEditor = editor;
                    metadataEditorSnapshot = displayed;
                    metadataEditorViewModel = viewModel;
                }
            }
            else
            {
                editor?.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            }
        }

        private void MetadataEditor_LostFocus(object sender, RoutedEventArgs e)
        {
            CommitMetadataEditor();
        }

        private void MetadataEditor_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is TrainPathToolWindowViewModel viewModel)
                viewModel.CommitMetadata();
        }

        private void PathEditorTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.Source == PathEditorTabs)
            {
                CommitWaitEditor();
                CommitMetadataEditor();
            }
            if (!IsLoaded || !IsVisible || e.Source != PathEditorTabs || PathEditorTabs.SelectedIndex < 0
                || DataContext is not TrainPathToolWindowViewModel viewModel
                || Mouse.LeftButton != MouseButtonState.Pressed && !PathEditorTabs.IsKeyboardFocusWithin)
            {
                return;
            }

            viewModel.SelectedTabIndex = PathEditorTabs.SelectedIndex;
        }

        private void WaitTimeTextBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            if (sender is TextBox textBox)
                e.Handled = !IsValidWaitTimeEdit(textBox, e.Text);
        }

        private void WaitTimeTextBox_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            if (sender is not TextBox textBox || !e.SourceDataObject.GetDataPresent(DataFormats.UnicodeText))
            {
                e.CancelCommand();
                return;
            }

            string pastedText = e.SourceDataObject.GetData(DataFormats.UnicodeText) as string;
            if (!IsValidWaitTimeEdit(textBox, pastedText))
                e.CancelCommand();
        }

        // Accept only an empty value or a non-negative Int32. Building the proposed full text also handles
        // selection replacement and prevents a sequence of individually valid digits from overflowing Int32.
        private static bool IsValidWaitTimeEdit(TextBox textBox, string insertedText)
        {
            if (textBox == null || insertedText == null || insertedText.Any(character => !char.IsDigit(character)))
                return false;

            string currentText = textBox.Text ?? string.Empty;
            string proposedText = currentText.Remove(textBox.SelectionStart, textBox.SelectionLength)
                .Insert(textBox.SelectionStart, insertedText);

            return proposedText.Length == 0 || int.TryParse(proposedText, out _);
        }
    }
}
