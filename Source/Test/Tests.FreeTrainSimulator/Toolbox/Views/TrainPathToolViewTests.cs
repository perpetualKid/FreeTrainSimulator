using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;
using FreeTrainSimulator.Toolbox.Views;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Tests.FreeTrainSimulator.Toolbox.Hosting;
using Tests.FreeTrainSimulator.Toolbox.PathEditing;
using Tests.FreeTrainSimulator.Toolbox.ToolWindows;

using Vector3 = Microsoft.Xna.Framework.Vector3;

namespace Tests.FreeTrainSimulator.Toolbox.Views
{
    [STATestClass]
    [DoNotParallelize]
    [OSCondition(OperatingSystems.Windows)]
    public class TrainPathToolViewTests
    {
        public TestContext TestContext { get; set; }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false, "current")]
        [DataRow(true, "current")]
        [DataRow(false, "previous-focus")]
        [DataRow(true, "previous-focus")]
        [DataRow(false, "polled-undo")]
        [DataRow(true, "polled-undo")]
        [DataRow(false, "closed")]
        [DataRow(true, "closed")]
        [DataRow(false, "reopened")]
        [DataRow(true, "reopened")]
        [DataRow(false, "data-context")]
        [DataRow(true, "data-context")]
        [DataRow(false, "superseded")]
        [DataRow(true, "superseded")]
        [DataRow(false, "reload")]
        [DataRow(true, "reload")]
        [DataRow(false, "buffer-reload")]
        [DataRow(true, "buffer-reload")]
        [DataRow(false, "buffer-reload-enter")]
        [DataRow(true, "buffer-reload-enter")]
        [DataRow(false, "metadata")]
        [DataRow(true, "metadata")]
        [DataRow(false, "metadata-reload")]
        [DataRow(true, "metadata-reload")]
        [DataRow(false, "metadata-previous-focus")]
        [DataRow(true, "metadata-previous-focus")]
        [DataRow(false, "rejected-admission")]
        [DataRow(true, "rejected-admission")]
        [DataRow(true, "right-click-target")]
        public async Task WhenBufferedWaitIsCommittedThenNodeMenuUsesAcknowledgedSnapshot(bool contextMenu, string transition)
        {
            ArgumentNullException.ThrowIfNull(transition, nameof(transition));
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(true));
                    int nodeIndex = SeparatedPassingFixture.Index(source, 4);
                    editor.SelectAuthoredNode(nodeIndex);
                    Queue<Action> commands = new Queue<Action>();
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue,
                        () => { }, () => { }, _ => { }, () => { }, () => { })
                    {
                        Active = true
                    };
                    bridge.RefreshSnapshot();
                    using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                    {
                        using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                        {
                            viewModel.Start();
                            TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                            Window window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                            try
                            {
                                window.Show();
                                SettleLayout(window);
                                DrainCommands(commands);
                                ((Expander)view.FindName("NodeDetailsExpander")).IsExpanded = true;
                                ComboBox operation = (ComboBox)view.FindName("WaitOperationSelector");
                                Assert.IsTrue(operation.Focus());
                                operation.SelectedItem = viewModel.WaitOperationOptions.Single(option => option.OperationType == WaitOperationType.BasicWait);
                                SettleLayout(window);
                                TextBox input = (TextBox)view.FindName("WaitTimeEditor");
                                Assert.IsTrue(input.Focus());
                                input.Text = "37";
                                TrainPathNodeItemViewModel target = viewModel.SelectedNode;
                                TextBox metadataInput = null;
                                if (transition.StartsWith("metadata", StringComparison.Ordinal))
                                {
                                    ((TabControl)view.FindName("PathEditorTabs")).SelectedIndex = TrainPathToolWindowViewModel.PathsTabIndex;
                                    SettleLayout(window);
                                    metadataInput = Descendants(view).OfType<TextBox>().Single(element => AutomationProperties.GetName(element) == "Path name");
                                    Assert.IsTrue(metadataInput.Focus());
                                    metadataInput.Text = "Buffered name";
                                }
                                if (transition is "previous-focus" or "right-click-target" or "metadata-previous-focus")
                                {
                                    Assert.IsTrue(((TabControl)view.FindName("PathEditorTabs")).Focus());
                                    Assert.IsNotNull(viewModel.PendingInlineInput, "Lost focus must queue the text before opening the menu.");
                                }
                                if (transition == "polled-undo")
                                {
                                    Assert.IsTrue(((TabControl)view.FindName("PathEditorTabs")).Focus());
                                    DrainCommands(commands);
                                    bridge.RefreshSnapshot();
                                    viewModel.Start();
                                    Assert.AreEqual(37, viewModel.SelectedNode.WaitTime);
                                    viewModel.UndoCommand.Execute(null);
                                    DrainCommands(commands);
                                    bridge.RefreshSnapshot();
                                    viewModel.Start();
                                    Assert.IsNull(viewModel.SelectedNode.WaitTime);
                                }
                                if (transition is "buffer-reload" or "buffer-reload-enter" or "metadata-reload")
                                {
                                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(true));
                                    editor.SelectAuthoredNode(nodeIndex);
                                    bridge.RefreshSnapshot();
                                    viewModel.Start();
                                    if (metadataInput != null)
                                        metadataInput.Text = "Stale name";
                                    else
                                        input.Text = "37";
                                    if (transition == "buffer-reload-enter")
                                    {
                                        input.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(input), Environment.TickCount, Key.Enter)
                                        {
                                            RoutedEvent = Keyboard.PreviewKeyDownEvent,
                                        });
                                    }
                                }
                                if (transition == "right-click-target")
                                    target = viewModel.Nodes.Last();
                                if (metadataInput != null)
                                {
                                    ((TabControl)view.FindName("PathEditorTabs")).SelectedIndex = TrainPathToolWindowViewModel.EditorTabIndex;
                                    SettleLayout(window);
                                }
                                ItemsControl menu = BeginNodeMenu(view, window, viewModel, contextMenu, target);
                                Action[] delayed = commands.ToArray();
                                commands.Clear();
                                if (transition is "closed" or "reopened" or "rejected-admission")
                                {
                                    if (menu is ContextMenu popup)
                                        popup.IsOpen = false;
                                    else
                                        ((MenuItem)menu).IsSubmenuOpen = false;
                                }
                                if (transition == "reopened")
                                    menu = BeginNodeMenu(view, window, viewModel, contextMenu, target);
                                if (transition == "data-context")
                                {
                                    view.DataContext = null;
                                    view.DataContext = viewModel;
                                }
                                if (transition == "reload")
                                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(true));
                                if (transition != "rejected-admission")
                                    foreach (Action command in delayed)
                                        command();
                                if (transition == "superseded")
                                {
                                    Assert.IsTrue(editor.SetMetadataCommand("Superseding revision", "", "", false).Success);
                                    bridge.RefreshSnapshot();
                                }
                                DrainCommands(commands);
                                SettleLayout(window);
                                DrainCommands(commands);
                                SettleLayout(window);

                                bridge.RefreshSnapshot();
                                Assert.AreEqual(transition is "reload" or "buffer-reload" or "buffer-reload-enter" or "metadata-reload" or "rejected-admission" or "polled-undo" ? (int?)null : 37,
                                    bridge.CaptureTrainPathSnapshot().Nodes.Single(node => node.Index == nodeIndex).WaitTime);
                                if (metadataInput != null)
                                    Assert.AreEqual(transition == "metadata-reload" ? source.Name : "Buffered name", bridge.CaptureTrainPathSnapshot().PathName);
                                bool expectedActions = transition is "current" or "previous-focus" or "reopened" or "buffer-reload" or "buffer-reload-enter"
                                    or "right-click-target" or "metadata" or "metadata-previous-focus" or "polled-undo";
                                Assert.AreEqual(expectedActions, menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled), "Only the current acknowledged opening may receive actions.");
                                if (transition is "current" or "previous-focus" or "reopened")
                                    Assert.AreEqual(37, viewModel.SelectedNode.WaitTime);
                                if (transition == "right-click-target")
                                    Assert.AreEqual(target.Index, editor.SelectedAuthoredNodeIndex);
                                if (!expectedActions)
                                    Assert.IsFalse((menu is MenuItem closedMenuItem && closedMenuItem.IsSubmenuOpen) || (menu is ContextMenu closedContextMenu && closedContextMenu.IsOpen));
                            }
                            finally
                            {
                                window.Close();
                            }
                        }
                    }
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false, "current")]
        [DataRow(true, "current")]
        [DataRow(false, "closed")]
        [DataRow(true, "closed")]
        [DataRow(false, "reopened")]
        [DataRow(true, "reopened")]
        [DataRow(false, "data-context")]
        [DataRow(true, "data-context")]
        [DataRow(false, "stale")]
        [DataRow(true, "stale")]
        [DataRow(false, "superseded")]
        [DataRow(true, "superseded")]
        [DataRow(false, "rejected-admission")]
        [DataRow(true, "rejected-admission")]
        [DataRow(true, "right-click-target")]
        public async Task WhenWpfNodeMenuOpensThenEditorAccessStaysOnSeparateOwner(bool contextMenu, string transition)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                StaControlHost owner = await StaControlHost.StartAsync().ConfigureAwait(true);
                await using (owner.ConfigureAwait(true))
                {
                    PathEditor editor = null;
                    Queue<Action> commands = new Queue<Action>();
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() =>
                    {
                        Assert.AreEqual(owner.OwnerThreadId, Environment.CurrentManagedThreadId, "WPF must use only the published snapshot.");
                        return editor;
                    }, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { })
                    { Active = true };
                    await owner.OnOwnerAsync(() =>
                    {
                        editor = new PathEditor(fixture.Content);
                        PathModel source = SeparatedPassingFixture.CreateMain();
                        Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                        editor.SelectAuthoredNode(SeparatedPassingFixture.Index(source, 4));
                        bridge.RefreshSnapshot();
                    }).ConfigureAwait(true);
                    try
                    {
                        using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                        {
                            using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                            {
                                viewModel.Start();
                                TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                                Window window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                                try
                                {
                                    window.Show();
                                    SettleLayout(window);
                                    await owner.OnOwnerAsync(() => DrainCommands(commands)).ConfigureAwait(true);
                                    TrainPathNodeItemViewModel target = viewModel.SelectedNode;
                                    if (transition == "right-click-target")
                                    {
                                        viewModel.UserSelectNode(viewModel.Nodes.Last());
                                        await owner.OnOwnerAsync(() => DrainCommands(commands)).ConfigureAwait(true);
                                    }
                                    ItemsControl menu = BeginNodeMenu(view, window, viewModel, contextMenu, target);
                                    Action[] pending = commands.ToArray();
                                    commands.Clear();
                                    void close()
                                    {
                                        if (menu is ContextMenu popup)
                                            popup.IsOpen = false;
                                        else
                                            ((MenuItem)menu).IsSubmenuOpen = false;
                                    }
                                    if (transition is "closed" or "reopened")
                                        close();
                                    if (transition == "reopened")
                                        menu = BeginNodeMenu(view, window, viewModel, contextMenu, target);
                                    if (transition == "data-context")
                                    {
                                        view.DataContext = null;
                                        view.DataContext = viewModel;
                                    }
                                    // MSTest resumes on its STA queue without pumping WPF before the owner's publication completes.
                                    DispatcherOperation queuedWpfWork = window.Dispatcher.BeginInvoke(new Action(() => { }));
                                    await owner.OnOwnerAsync(() =>
                                    {
                                        if (transition == "stale")
                                            Assert.IsTrue(editor.InitializePathAsync(editor.TryCaptureCurrentPathModel(), TestContext.CancellationToken).GetAwaiter().GetResult());
                                        if (transition != "rejected-admission")
                                            foreach (Action command in pending)
                                                command();
                                        if (transition == "superseded")
                                        {
                                            Assert.IsTrue(editor.SetMetadataCommand("New owner revision", "", "", false).Success);
                                            bridge.RefreshSnapshot();
                                        }
                                    }).WaitAsync(TestContext.CancellationToken).ConfigureAwait(true);
                                    Assert.AreEqual(DispatcherOperationStatus.Pending, queuedWpfWork.Status, "Only SettleLayout should drain the WPF dispatcher.");
                                    SettleLayout(window);
                                    Assert.AreEqual(DispatcherOperationStatus.Completed, queuedWpfWork.Status);
                                    if (transition == "right-click-target")
                                    {
                                        await owner.OnOwnerAsync(() => DrainCommands(commands)).ConfigureAwait(true);
                                        SettleLayout(window);
                                    }
                                    bool hasActions = menu.Items.OfType<MenuItem>().Any(item => item.IsEnabled);
                                    Assert.AreEqual(transition is "current" or "right-click-target", hasActions);
                                    if (transition is "closed" or "data-context" or "stale" or "superseded")
                                        Assert.IsFalse((menu is MenuItem closedMenuItem && closedMenuItem.IsSubmenuOpen) || (menu is ContextMenu closedContextMenu && closedContextMenu.IsOpen));
                                    if (transition == "reopened")
                                    {
                                        Assert.IsTrue((menu is MenuItem reopenedMenuItem && reopenedMenuItem.IsSubmenuOpen) || (menu is ContextMenu reopenedContextMenu && reopenedContextMenu.IsOpen));
                                        await owner.OnOwnerAsync(() => DrainCommands(commands)).ConfigureAwait(true);
                                        SettleLayout(window);
                                        Assert.Contains(item => item.IsEnabled, menu.Items.OfType<MenuItem>());
                                    }
                                    if (transition == "right-click-target")
                                    {
                                        MenuItem remove = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, global::FreeTrainSimulator.Toolbox.MainWindow.GetMapContextMenuCaption(new MapContextMenuItem(MapContextMenuAction.RemoveViaPoint, target.Index))));
                                        remove.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                                        await owner.OnOwnerAsync(() =>
                                        {
                                            DrainCommands(commands);
                                            Assert.IsFalse(editor.TryCaptureCurrentPathModel().PathNodes.Any(node => node.NodeIndex == 4));
                                        }).ConfigureAwait(true);
                                    }
                                }
                                finally
                                {
                                    window.Close();
                                }
                            }
                        }
                    }
                    finally
                    {
                        await owner.OnOwnerAsync(() => editor.Dispose()).ConfigureAwait(true);
                    }
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false, 0, "replace")]
        [DataRow(true, 0, "replace")]
        [DataRow(false, 1, "replace")]
        [DataRow(true, 1, "replace")]
        [DataRow(false, 0, "reload")]
        [DataRow(true, 0, "reload")]
        [DataRow(false, 1, "reload")]
        [DataRow(true, 1, "reload")]
        [DataRow(false, 0, "edit-undo")]
        [DataRow(true, 0, "edit-undo")]
        [DataRow(false, 1, "edit-undo")]
        [DataRow(true, 1, "edit-undo")]
        [DataRow(false, 0, "placement")]
        [DataRow(true, 0, "placement")]
        [DataRow(false, 1, "placement")]
        [DataRow(true, 1, "placement")]
        public async Task WhenWpfNodeMenuOwnerChangesThenCapturedActionCannotEditCurrentPath(bool contextMenu, int changeStage, string change)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    using (PathEditor replacement = new PathEditor(fixture.Content))
                    {
                        PathModel source = SeparatedPassingFixture.CreateMain();
                        Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                        Assert.IsTrue(replacement.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                        PathEditor current = editor;
                        int nodeIndex = SeparatedPassingFixture.Index(source, 4);
                        editor.SelectAuthoredNode(nodeIndex);
                        replacement.SelectAuthoredNode(nodeIndex);
                        Queue<Action> commands = new Queue<Action>();
                        TrainPathToolWindow bridge = new TrainPathToolWindow(() => current, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                        bridge.RefreshSnapshot();
                        using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                        {
                            using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                            {
                                viewModel.Start();
                                TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                                Window window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                                try
                                {
                                    window.Show();
                                    SettleLayout(window);
                                    DrainCommands(commands);
                                    MenuItem action = OpenNodeMenu(view, window, viewModel, contextMenu, commands).OfType<MenuItem>()
                                        .Single(item => Equals(item.Header, global::FreeTrainSimulator.Toolbox.MainWindow.GetMapContextMenuCaption(
                                            new MapContextMenuItem(MapContextMenuAction.RemoveViaPoint, nodeIndex))));
                                    DrainCommands(commands);
                                    Action[] stages = { () => { }, () => { } };
                                    stages[changeStage] = change switch
                                    {
                                        "replace" => () => current = replacement,
                                        "reload" => () => Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult()),
                                        "edit-undo" => () =>
                                        {
                                            Assert.IsTrue(editor.SetMetadataCommand("Changed", source.Start, source.End, false).Success);
                                            Assert.IsTrue(editor.Undo());
                                        }
                                        ,
                                        "placement" => () => Assert.IsTrue(editor.BeginMoveNodeCommand(nodeIndex).Success),
                                        _ => throw new ArgumentOutOfRangeException(nameof(change)),
                                    };
                                    stages[0]();
                                    action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                                    stages[1]();
                                    PathModel expected = current.TryCaptureCurrentPathModel();
                                    PathEditorPlacementMode expectedPlacement = current.PlacementMode;
                                    commands.Dequeue()();

                                    Assert.AreSame(expected, current.TryCaptureCurrentPathModel());
                                    Assert.AreEqual(expectedPlacement, current.PlacementMode);
                                    Assert.IsEmpty(commands, "Menu dispatch must not queue a second mutation callback.");
                                }
                                finally
                                {
                                    window.Close();
                                }
                            }
                        }
                    }
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false, 0, "restart")]
        [DataRow(true, 0, "restart")]
        [DataRow(false, 1, "restart")]
        [DataRow(true, 1, "restart")]
        [DataRow(false, 0, "via")]
        [DataRow(true, 0, "via")]
        [DataRow(false, 1, "via")]
        [DataRow(true, 1, "via")]
        [DataRow(false, 0, "phase")]
        [DataRow(true, 0, "phase")]
        [DataRow(false, 1, "phase")]
        [DataRow(true, 1, "phase")]
        public async Task WhenWpfGuidedMenuInteractionChangesThenStaleCancelCannotAffectCurrentDraft(bool contextMenu, int changeStage, string change)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    int split = SeparatedPassingFixture.Index(source, 3);
                    int rejoin = SeparatedPassingFixture.Index(source, 6);
                    BeginGuidedMenuDraft(editor, split, rejoin);
                    WithWpfNodeMenu(editor, rejoin, MapContextMenuAction.CancelPassingBranch, contextMenu, (commands, action, _) =>
                    {
                        Action[] stages = { () => { }, () => { } };
                        stages[changeStage] = change switch
                        {
                            "restart" => () =>
                            {
                                Assert.IsTrue(editor.CancelPassingBranchCommand().Success);
                                BeginGuidedMenuDraft(editor, split, rejoin);
                            }
                            ,
                            "via" => () => Assert.IsTrue(editor.PreviewPassingBranchViaCommand(new PathNode(new WorldLocation(SeparatedPassingFixture.Via(3).Location.Tile, new Vector3(60, 0, 100)))
                            { NodeType = PathNodeType.Via, NodeIndex = 5, NextMainNode = -1, NextSidingNode = -1 }, false).Success),
                            "phase" => () =>
                            {
                                Assert.IsTrue(editor.CancelPassingBranchCommand().Success);
                                Assert.IsTrue(editor.BeginPassingBranchCommand(split).Success);
                            }
                            ,
                            _ => throw new ArgumentOutOfRangeException(nameof(change)),
                        };
                        stages[0]();
                        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        stages[1]();
                        PathModel expected = editor.TryCaptureCurrentPathModel();
                        (long, PassingBranchAuthoringPhase, PathEditorPlacementMode, bool) expectedInteraction = (editor.PassingBranchInteractionRevision, editor.PassingBranchPhase, editor.PlacementMode, editor.CanCommitPlacement);
                        commands.Dequeue()();

                        Assert.AreEqual(expectedInteraction,
                            (editor.PassingBranchInteractionRevision, editor.PassingBranchPhase, editor.PlacementMode, editor.CanCommitPlacement));
                        Assert.AreSame(expected, editor.TryCaptureCurrentPathModel());
                        Assert.IsEmpty(commands);
                    });
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenOnlyWpfNodeSelectionChangesThenMenuStillEditsCapturedNode(bool contextMenu)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    WithWpfNodeMenu(editor, SeparatedPassingFixture.Index(source, 4), MapContextMenuAction.RemoveViaPoint, contextMenu, (commands, action, viewModel) =>
                    {
                        viewModel.UserSelectNode(viewModel.Nodes.Single(node => node.Index == SeparatedPassingFixture.Index(source, 9)));
                        commands.Dequeue()();
                        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        commands.Dequeue()();

                        Assert.AreEqual((false, true), (editor.TryCaptureCurrentPathModel().PathNodes.Any(node => node.NodeIndex == 4),
                        editor.TryCaptureCurrentPathModel().PathNodes.Any(node => node.NodeIndex == 9)));
                        Assert.IsEmpty(commands);
                    });
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenWpfGuidedMenuOwnerRemainsCurrentThenCapturedConfirmationCommitsDraft(bool contextMenu)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    int rejoin = SeparatedPassingFixture.Index(source, 6);
                    BeginGuidedMenuDraft(editor, SeparatedPassingFixture.Index(source, 3), rejoin);
                    WithWpfNodeMenu(editor, rejoin, MapContextMenuAction.ConfirmPassingBranchVia, contextMenu, (commands, action, _) =>
                    {
                        action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        commands.Dequeue()();

                        Assert.AreEqual((PassingBranchAuthoringPhase.Idle, 13), (editor.PassingBranchPhase, editor.TryCaptureCurrentPathModel().PathNodes.Length));
                        Assert.IsEmpty(commands);
                    });
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        public async Task WhenNodeMenuIsCapturedThenCollectionOwnerIsRecheckedBeforePublication()
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, action => action(),
                        () => { }, () => { }, _ => { }, () => { }, () => { });

                    PathEditorMenuRequest request = TrainPathToolWindowTests.CaptureNodeMenuRequest(bridge, SeparatedPassingFixture.Index(source, 4), null);

                    Assert.AreEqual((true, true), (request.IsCurrent(editor), request.Items.Any(item => item.Action == MapContextMenuAction.RemoveViaPoint)));
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [DataRow("reload")]
        [DataRow("edit-undo")]
        [DataRow("placement")]
        public async Task WhenOwnershipChangesBeforeNodeMenuEntriesAreAttachedThenRequestIsRejected(string change)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    int nodeIndex = SeparatedPassingFixture.Index(source, 4);
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });
                    PathEditorMenuRequest ownership = PathEditorMenuRequest.Capture(editor);
                    ImmutableArray<MapContextMenuItem> entries = TrainPathToolWindowTests.CaptureNodeMenuRequest(bridge, nodeIndex, null).Items;
                    Action changeOwnership = change switch
                    {
                        "reload" => () => Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult()),
                        "edit-undo" => () =>
                        {
                            Assert.IsTrue(editor.SetMetadataCommand("Changed", source.Start, source.End, false).Success);
                            Assert.IsTrue(editor.Undo());
                        }
                        ,
                        "placement" => () => Assert.IsTrue(editor.BeginMoveNodeCommand(nodeIndex).Success),
                        _ => throw new ArgumentOutOfRangeException(nameof(change)),
                    };

                    changeOwnership();
                    PathEditorMenuRequest request = ownership.WithItems(entries, editor);

                    Assert.AreSame(PathEditorMenuRequest.Empty, request);
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [DataRow("restart")]
        [DataRow("via")]
        [DataRow("phase")]
        public async Task WhenDraftChangesBeforeNodeMenuEntriesAreAttachedThenRequestIsRejected(string change)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    int split = SeparatedPassingFixture.Index(source, 3);
                    int rejoin = SeparatedPassingFixture.Index(source, 6);
                    BeginGuidedMenuDraft(editor, split, rejoin);
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });
                    PathEditorMenuRequest ownership = PathEditorMenuRequest.Capture(editor);
                    ImmutableArray<MapContextMenuItem> entries = TrainPathToolWindowTests.CaptureNodeMenuRequest(bridge, rejoin, null).Items;
                    Action changeDraft = change switch
                    {
                        "restart" => () =>
                        {
                            Assert.IsTrue(editor.CancelPassingBranchCommand().Success);
                            BeginGuidedMenuDraft(editor, split, rejoin);
                        }
                        ,
                        "via" => () => Assert.IsTrue(editor.PreviewPassingBranchViaCommand(new PathNode(
                            new WorldLocation(SeparatedPassingFixture.Via(3).Location.Tile, new Vector3(60, 0, 100)))
                        { NodeType = PathNodeType.Via, NodeIndex = 5, NextMainNode = -1, NextSidingNode = -1 }, false).Success),
                        "phase" => () =>
                        {
                            Assert.IsTrue(editor.CancelPassingBranchCommand().Success);
                            Assert.IsTrue(editor.BeginPassingBranchCommand(split).Success);
                        }
                        ,
                        _ => throw new ArgumentOutOfRangeException(nameof(change)),
                    };

                    changeDraft();
                    PathEditorMenuRequest request = ownership.WithItems(entries, editor);

                    Assert.AreSame(PathEditorMenuRequest.Empty, request);
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        public async Task WhenOnlySelectionChangesBeforeEntriesAreAttachedThenFrozenRequestRemainsUsable()
        {
            using SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true);
            using PathEditor editor = new PathEditor(fixture.Content);
            PathModel source = SeparatedPassingFixture.CreateMain();
            Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { });
            PathEditorMenuRequest ownership = PathEditorMenuRequest.Capture(editor);
            ImmutableArray<MapContextMenuItem> entries = TrainPathToolWindowTests.CaptureNodeMenuRequest(bridge, SeparatedPassingFixture.Index(source, 4), null).Items;

            editor.SelectAuthoredNode(SeparatedPassingFixture.Index(source, 9));
            PathEditorMenuRequest request = ownership.WithItems(entries, editor);

            Assert.AreEqual((true, true, true), (ownership.Items.IsEmpty, request.Items == entries, request.IsCurrent(editor)));
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [DataRow(false)]
        [DataRow(true)]
        public async Task WhenCurrentEditorChangesBeforeNodeMenuPublicationThenEntriesAreRejected(bool unavailable)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    using (PathEditor replacement = new PathEditor(fixture.Content))
                    {
                        PathModel source = SeparatedPassingFixture.CreateMain();
                        Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                        Assert.IsTrue(replacement.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                        PathEditor current = editor;
                        Action onRead = null;
                        PathEditor next = unavailable ? null : replacement;
                        TrainPathToolWindow bridge = new TrainPathToolWindow(() =>
                        {
                            PathEditor captured = current;
                            onRead?.Invoke();
                            return captured;
                        }, () => null, action => action(), () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                        bridge.RefreshSnapshot();
                        PathEditorMenuRequest ownership = bridge.CaptureTrainPathSnapshot().NodeMenuOwnership;
                        onRead = () => { current = next; onRead = null; };
                        PathEditorMenuRequest request = null;
                        bridge.RequestNodeMenu(ownership, SeparatedPassingFixture.Index(source, 4), result => request = result);

                        Assert.AreSame(PathEditorMenuRequest.Empty, request);
                    }
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false, "reload")]
        [DataRow(true, "reload")]
        [DataRow(false, "restart")]
        [DataRow(true, "restart")]
        public async Task WhenOwnershipChangesDuringWpfMenuConstructionThenNoActionIsPublished(bool contextMenu, string change)
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    int split = SeparatedPassingFixture.Index(source, 3);
                    int rejoin = SeparatedPassingFixture.Index(source, 6);
                    Dictionary<string, Action> prepare = new Dictionary<string, Action>
                    {
                        ["reload"] = () => { },
                        ["restart"] = () => BeginGuidedMenuDraft(editor, split, rejoin),
                    };
                    prepare[change]();
                    editor.SelectAuthoredNode(rejoin);
                    Action changeOwnership = change switch
                    {
                        "reload" => () => Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult()),
                        "restart" => () =>
                        {
                            Assert.IsTrue(editor.CancelPassingBranchCommand().Success);
                            BeginGuidedMenuDraft(editor, split, rejoin);
                        }
                        ,
                        _ => throw new ArgumentOutOfRangeException(nameof(change)),
                    };
                    Queue<Action> commands = new Queue<Action>();
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                    {
                        using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                        {
                            viewModel.Start();
                            TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                            Window window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                            try
                            {
                                window.Show();
                                SettleLayout(window);
                                DrainCommands(commands);

                                viewModel.Stop();
                                commands.Enqueue(changeOwnership);
                                object[] entries = OpenNodeMenu(view, window, viewModel, contextMenu, commands).ToArray();

                                Assert.IsEmpty(entries.OfType<MenuItem>());
                            }
                            finally
                            {
                                window.Close();
                            }
                        }
                    }
                }
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        public async Task WhenNodeActionsFirstOpensWithoutANodeThenItCanExpandAgainForASelectedNode()
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            { using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                    {
                        PathEditor currentEditor = null;
                        Queue<Action> commands = new Queue<Action>();
                        TrainPathToolWindow bridge = new TrainPathToolWindow(() => currentEditor, () => null, commands.Enqueue,
                            () => { }, () => { }, _ => { }, () => { }, () => { })
                        { Active = true };
                        using (TrainPathToolWindowViewModel model = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                        {
                            using (TrainPathToolView view = new TrainPathToolView { DataContext = model })
                            {
                                model.Start();
                                Window window = new Window { Content = view, Width = 320, Height = 700, ShowInTaskbar = false };
                                try
                                {
                                    window.Show();
                                    SettleLayout(window);
                                    MenuItem menu = (MenuItem)view.FindName("NodeActionsMenuItem");
                                    MenuItemAutomationPeer peer = new MenuItemAutomationPeer(menu);
                                    IExpandCollapseProvider dropdown = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse);
                                    Assert.IsNotNull(dropdown);
                                    dropdown.Expand();
                                    DrainCommands(commands);
                                    SettleLayout(window);
                                    Assert.IsTrue(menu.IsSubmenuOpen);
                                    MenuItem hint = menu.Items.OfType<MenuItem>().Single();
                                    Assert.IsFalse(hint.IsEnabled);
                                    Assert.AreEqual("Select a node to see its actions.", hint.Header);
                                    dropdown.Collapse();

                                    PathModel path = SeparatedPassingFixture.CreateMain();
                                    Assert.IsTrue(editor.InitializePathAsync(path, TestContext.CancellationToken).GetAwaiter().GetResult());
                                    int nodeIndex = SeparatedPassingFixture.Index(path, 4);
                                    editor.SelectAuthoredNode(nodeIndex);
                                    currentEditor = editor;
                                    bridge.RefreshSnapshot();
                                    model.Start();
                                    SettleLayout(window);
                                    Assert.AreEqual(nodeIndex, model.SelectedNode?.Index);

                                    dropdown = (IExpandCollapseProvider)peer.GetPattern(PatternInterface.ExpandCollapse);
                                    Assert.IsNotNull(dropdown, "An empty opening must not turn Node actions into a leaf menu item.");
                                    dropdown.Expand();
                                    DrainCommands(commands);
                                    SettleLayout(window);
                                    Assert.IsTrue(menu.IsSubmenuOpen);
                                    Assert.Contains(item => item.IsEnabled && Equals(item.Header,
                                        global::FreeTrainSimulator.Toolbox.MainWindow.GetMapContextMenuCaption(new MapContextMenuItem(MapContextMenuAction.RemoveViaPoint, nodeIndex))),
                                        menu.Items.OfType<MenuItem>());
                                }
                                finally
                                {
                                    window.Close();
                                }
                            }
                        }
                    }
                }
            }
        }

        [TestMethod]
        public void WhenNoEditorExistsThenNodeMenuCaptureAndDispatchAreEmptyAndSafe()
        {
            Queue<Action> commands = new Queue<Action>();
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { });
            PathEditorMenuRequest request = TrainPathToolWindowTests.CaptureNodeMenuRequest(bridge, 0, commands);

            bridge.ExecuteNodeAction(request, new MapContextMenuItem(MapContextMenuAction.RemoveViaPoint, 0));
            commands.Dequeue()();

            Assert.AreEqual((true, false, 0), (request.Items.IsEmpty, request.IsCurrent(null), commands.Count));
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        public async Task WhenEntryDoesNotBelongToCapturedNodeMenuThenCurrentOwnerIsNotMutated()
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(editor.InitializePathAsync(source, TestContext.CancellationToken).GetAwaiter().GetResult());
                    Queue<Action> commands = new Queue<Action>();
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { });
                    PathEditorMenuRequest request = TrainPathToolWindowTests.CaptureNodeMenuRequest(bridge, SeparatedPassingFixture.Index(source, 4), commands);
                    PathModel expected = editor.TryCaptureCurrentPathModel();

                    bridge.ExecuteNodeAction(request, new MapContextMenuItem(MapContextMenuAction.RemoveViaPoint, SeparatedPassingFixture.Index(source, 9)));
                    commands.Dequeue()();

                    Assert.AreSame(expected, editor.TryCaptureCurrentPathModel());
                }
            }
        }

        private static void BeginGuidedMenuDraft(PathEditor editor, int split, int rejoin)
        {
            Assert.IsTrue(editor.BeginPassingBranchCommand(split).Success);
            Assert.IsTrue(editor.RejoinPassingBranchWithViaCommand(rejoin).Success);
            Assert.IsTrue(editor.PreviewPassingBranchViaCommand(SeparatedPassingFixture.Via(3), false).Success);
        }

        private static void WithWpfNodeMenu(PathEditor editor, int nodeIndex, MapContextMenuAction actionKind, bool contextMenu,
            Action<Queue<Action>, MenuItem, TrainPathToolWindowViewModel> verify)
        {
            editor.SelectAuthoredNode(nodeIndex);
            Queue<Action> commands = new Queue<Action>();
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
            bridge.RefreshSnapshot();
            using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
            {
                using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                {
                    viewModel.Start();
                    TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                    Window window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                    try
                    {
                        window.Show();
                        SettleLayout(window);
                        DrainCommands(commands);
                        MenuItem action = OpenNodeMenu(view, window, viewModel, contextMenu, commands).OfType<MenuItem>()
                            .Single(item => Equals(item.Header, global::FreeTrainSimulator.Toolbox.MainWindow.GetMapContextMenuCaption(new MapContextMenuItem(actionKind, nodeIndex))));
                        DrainCommands(commands);
                        verify(commands, action, viewModel);
                    }
                    finally
                    {
                        window.Close();
                    }
                }
            }
        }

        private static object[] OpenNodeMenu(TrainPathToolView view, Window window, TrainPathToolWindowViewModel viewModel, bool contextMenu, Queue<Action> commands)
        {
            ItemsControl menu = BeginNodeMenu(view, window, viewModel, contextMenu, viewModel.SelectedNode);
            DrainCommands(commands);
            SettleLayout(window);
            return menu.Items.Cast<object>().ToArray();
        }

        private static ItemsControl BeginNodeMenu(TrainPathToolView view, Window window, TrainPathToolWindowViewModel viewModel, bool contextMenu, TrainPathNodeItemViewModel target)
        {
            if (!contextMenu)
            {
                MenuItem menu = Descendants(view).OfType<MenuItem>().Single(item => AutomationProperties.GetName(item) == "Node actions");
                menu.IsSubmenuOpen = true;
                return menu;
            }

            ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Nodes));
            list.ScrollIntoView(target);
            SettleLayout(window);
            ListViewItem row = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(target);
            ContextMenuEventArgs opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { row, true }, null);
            row.RaiseEvent(opening);
            list.ContextMenu.IsOpen = !opening.Handled;
            return list.ContextMenu;
        }

        private static void DrainCommands(Queue<Action> commands)
        {
            while (commands.TryDequeue(out Action command))
                command();
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow((int)PassingBranchAuthoringPhase.SelectingRejoin, "Rejoin with one passing via")]
        [DataRow((int)PassingBranchAuthoringPhase.ConfirmingVia, "Confirm passing via")]
        [DataRow((int)PassingBranchAuthoringPhase.PlacingVia, "Cancel")]
        public void WhenCurrentGuidedActionIsInvokedThenWpfCommandReachesBridge(int phase, string actionName)
        {
            Window window = null;
            try
            {
                Queue<Action> commands = new Queue<Action>();
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, commands.Enqueue, () => { }, () => { }, _ => { }, () => { }, () => { });
                typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge, CreateGuidedSnapshot((PassingBranchAuthoringPhase)phase, true));
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        Button button = Descendants(view).OfType<Button>().Single(control => control.IsVisible && Equals(control.Content, actionName));
                        Dictionary<string, ICommand> expected = new Dictionary<string, ICommand>
                        {
                            ["Rejoin with one passing via"] = viewModel.RejoinPassingBranchWithViaCommand,
                            ["Confirm passing via"] = viewModel.CommitPlacementCommand,
                            ["Cancel"] = viewModel.CancelPassingBranchCommand,
                        };
                        Assert.AreSame(expected[actionName], button.Command);
                        Assert.IsTrue(button.IsEnabled);
                        Assert.IsFalse(viewModel.IsPlacementPanelVisible);
                        Assert.IsFalse(viewModel.IsBuildingPanelVisible);

                        ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
                        SettleLayout(window);

                        Assert.HasCount(1, commands);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenCommandFeedbackIsClearedThenItsBoxNoLongerTakesSpace()
        {
            TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
            FieldInfo snapshot = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
            using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
            {
                using (TrainPathToolWindowViewModel model = new TrainPathToolWindowViewModel(bridge, scheduler))
                {
                    using (TrainPathToolView view = new TrainPathToolView { DataContext = model })
                    {
                        Window window = new Window { Content = view, Width = 320, Height = 400, ShowInTaskbar = false };
                        try
                        {
                            window.Show();
                            SettleLayout(window);
                            TextBox feedback = Descendants(view).OfType<TextBox>().Single(element => AutomationProperties.GetName(element) == "Command feedback");
                            Assert.AreEqual(Visibility.Collapsed, feedback.Visibility);

                            const string message = "Path cannot be saved.";
                            snapshot.SetValue(bridge, TrainPathSnapshot.Empty with { BlockedSaveMessage = message, BlockedSaveFeedbackVersion = 1 });
                            model.Start();
                            SettleLayout(window);
                            Assert.IsTrue(feedback.IsVisible);
                            Assert.IsTrue(feedback.IsReadOnly);
                            Assert.AreEqual(message, feedback.Text);

                            snapshot.SetValue(bridge, TrainPathSnapshot.Empty with { BlockedSaveFeedbackVersion = 2 });
                            model.Start();
                            SettleLayout(window);
                            Assert.AreEqual(Visibility.Collapsed, feedback.Visibility);
                            Assert.AreEqual(0, feedback.DesiredSize.Height);
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                }
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenGuidedViaHasNoPreviewThenWpfConfirmationIsDisabledUntilAuthoritativePreviewArrives()
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { },
                    () => { }, () => { }, _ => { }, () => { }, () => { });
                FieldInfo snapshotField = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                snapshotField.SetValue(bridge, CreateGuidedSnapshot(PassingBranchAuthoringPhase.PlacingVia, false));
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        Button button = Descendants(view).OfType<Button>().Single(control => control.IsVisible && Equals(control.Content, "Confirm passing via"));
                        Assert.IsFalse(button.IsEnabled);

                        snapshotField.SetValue(bridge, CreateGuidedSnapshot(PassingBranchAuthoringPhase.ConfirmingVia, true));
                        viewModel.Start();
                        SettleLayout(window);

                        Assert.IsTrue(button.IsEnabled);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        private static TrainPathSnapshot CreateGuidedSnapshot(PassingBranchAuthoringPhase phase, bool canConfirm)
        {
            return TrainPathSnapshot.Empty with
            {
                PassingBranchPhase = phase,
                PlacementMode = PathEditorPlacementMode.PassingBranchVia,
                Nodes = [new TrainPathNodeRow(2, PathNodeType.Via, true, 1, 3, -1, null, null)],
                SelectedNodeIndex = 2,
                CanRejoinPassingBranchWithVia = true,
                CanCancelPassingBranch = true,
                CanCancelPathInteraction = true,
                CanCommitPlacement = canConfirm,
            };
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(0, false)]
        [DataRow(1, false)]
        [DataRow(2, false)]
        [DataRow(3, false)]
        [DataRow(6, false)]
        [DataRow(2, true)]
        public void WhenSavedCheckboxesAreSelectedThenCombineMenuRequiresExactlyTwoLoadedBaselinesWithoutAnActivePath(int count, bool loading)
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, action => action(),
                    () => { }, () => { }, _ => Assert.Fail("Checkbox selection must not load an editor path."),
                    () => Assert.Fail("Checkbox selection must not unload an editor path."), () => { }, null,
                    (_, _) => Task.CompletedTask, null, _ => Task.CompletedTask)
                { Active = true };
                bridge.UpdateComparisons(Enumerable.Range(0, 6).Select(index => new TrainPathComparisonRow(index.ToString(System.Globalization.CultureInfo.InvariantCulture), "Saved " + index, 1,
                    index < count, index < count && loading, null, System.Drawing.Color.Empty)).ToImmutableArray());
                bridge.RefreshSnapshot();
                TrainPathSnapshot snapshot = bridge.CaptureTrainPathSnapshot();
                bridge.RefreshSnapshot();
                Assert.AreSame(snapshot, bridge.CaptureTrainPathSnapshot(), "An unchanged paths-only snapshot must be reused.");
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        MenuItem combine = (MenuItem)view.FindName("CombinePathsMenuItem");
                        MenuItem actions = (MenuItem)combine.Parent;
                        actions.IsSubmenuOpen = true;
                        SettleLayout(window);

                        Assert.AreEqual(count == 2 && !loading, combine.IsEnabled);
                        Assert.IsTrue(combine.IsVisible);
                        Assert.AreEqual("Path actions", AutomationProperties.GetName(actions));
                        Assert.AreSame(viewModel.CombineSelectedPathsCommand, combine.Command);
                        Assert.IsNull(viewModel.SelectedPath);
                        Assert.IsNull(view.FindName("CompositionSourcePicker"));
                        Assert.IsNull(view.FindName("AppendSavedPathButton"));
                        Assert.IsFalse(view.Resources.Contains("TrainPathCombineCellTemplate"));
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenExistingCheckboxesAreUsedThenCombineAndImmediateCancelDispatchFromPathActions()
        {
            Window window = null;
            try
            {
                List<bool> requests = new List<bool>();
                TrainPathComparisonRow[] rows = Enumerable.Range(0, 3).Select(index => new TrainPathComparisonRow(index.ToString(System.Globalization.CultureInfo.InvariantCulture), "Saved " + index, 1,
                    false, false, null, System.Drawing.Color.Empty)).ToArray();
                TrainPathToolWindow bridge = null;
                bridge = new TrainPathToolWindow(() => null, () => null, action => action(),
                    () => { }, () => { }, _ => Assert.Fail("Checkbox selection must not load an editor path."),
                    () => Assert.Fail("Checkbox selection must not unload an editor path."), () => { }, null, (id, selected) =>
                    {
                        int index = Array.FindIndex(rows, row => row.Id == id);
                        rows[index] = rows[index] with { IsSelected = selected };
                        bridge.UpdateComparisons(rows.ToImmutableArray());
                        bridge.RefreshSnapshot();
                        return Task.CompletedTask;
                    }, null, combine =>
                    {
                        requests.Add(combine);
                        bridge.UpdateCombineState(combine);
                        bridge.RefreshSnapshot();
                        return Task.CompletedTask;
                    })
                { Active = true };
                bridge.UpdatePaths(rows.Select(row => new global::FreeTrainSimulator.Models.Content.PathModelHeader { Id = row.Id, Name = row.Name }).ToImmutableArray());
                bridge.UpdateComparisons(rows.ToImmutableArray());
                bridge.RefreshSnapshot();
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Paths));
                        Assert.HasCount(3, ((GridView)list.View).Columns);
                        CheckBox[] checkboxes = Descendants(list).OfType<CheckBox>().Where(toggle => toggle.Name == "SavedPathComparisonToggle").ToArray();
                        MethodInfo click = typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
                        foreach (CheckBox checkbox in checkboxes.Take(2))
                        {
                            click.Invoke(checkbox, null);
                            viewModel.Start();
                            SettleLayout(window);
                        }
                        Assert.IsTrue(viewModel.CombineSelectedPathsCommand.CanExecute(null));
                        click.Invoke(checkboxes[2], null);
                        viewModel.Start();
                        Assert.IsFalse(viewModel.CombineSelectedPathsCommand.CanExecute(null));
                        click.Invoke(checkboxes[2], null);
                        viewModel.Start();
                        Assert.IsTrue(viewModel.CombineSelectedPathsCommand.CanExecute(null));
                        MenuItem combine = (MenuItem)view.FindName("CombinePathsMenuItem");
                        ((MenuItem)combine.Parent).IsSubmenuOpen = true;
                        SettleLayout(window);
                        ((IInvokeProvider)new MenuItemAutomationPeer(combine).GetPattern(PatternInterface.Invoke)).Invoke();
                        SettleLayout(window);
                        MenuItem cancel = (MenuItem)view.FindName("CancelPathCombineMenuItem");
                        Assert.IsTrue(viewModel.CancelPathCombineCommand.CanExecute(null));
                        ((MenuItem)cancel.Parent).IsSubmenuOpen = true;
                        SettleLayout(window);
                        ((IInvokeProvider)new MenuItemAutomationPeer(cancel).GetPattern(PatternInterface.Invoke)).Invoke();
                        SettleLayout(window);

                        Assert.AreSequenceEqual(expectedtruefalse, requests);
                        Assert.IsNull(viewModel.SelectedPath);
                        Assert.IsNull(list.SelectedItem);
                        Assert.AreEqual(2, viewModel.Paths.Count(path => path.IsCompared));
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(520, false)]
        [DataRow(180, true)]
        public void WhenWholePathReverseMenuItemIsInvokedThenItDispatchesTheBoundCommandAndTracksAvailability(int width, bool expectsOverflow)
        {
            Window window = null;
            try
            {
                int invocations = 0;
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => invocations++,
                    () => { }, () => { }, _ => { }, () => { }, () => { });
                FieldInfo snapshotField = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                snapshotField.SetValue(bridge, TrainPathSnapshot.Empty with { CanReversePath = true });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = width, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ToolBar toolbar = (ToolBar)view.FindName("PathEditorToolbar");
                        Assert.AreEqual(expectsOverflow, toolbar.HasOverflowItems);
                        Assert.AreSame(viewModel.NewPathCommand, ((Button)view.FindName("NewPathButton")).Command);
                        Assert.AreSame(viewModel.SavePathCommand, ((Button)view.FindName("SavePathButton")).Command);
                        Assert.AreSame(viewModel.UndoCommand, ((Button)view.FindName("UndoPathButton")).Command);
                        Assert.AreSame(viewModel.RedoCommand, ((Button)view.FindName("RedoPathButton")).Command);
                        MenuItem reverse = (MenuItem)view.FindName("ReversePathMenuItem");
                        MenuItem pathActions = (MenuItem)reverse.Parent;
                        Assert.IsTrue(pathActions.IsVisible, "Path actions must stay in the main toolbar row when icons overflow.");
                        bool correctMenu = ReferenceEquals(pathActions, ((MenuItem)view.FindName("ReResolvePathMenuItem")).Parent)
                            && AutomationProperties.GetName(pathActions) == "Path actions";
                        bool duplicateButton = Descendants(view).OfType<Button>().Any(button => ReferenceEquals(button.Command, viewModel.ReversePathCommand));
                        pathActions.IsSubmenuOpen = true;
                        SettleLayout(window);
                        bool enabled = reverse.IsEnabled && reverse.IsVisible && ReferenceEquals(reverse.Command, viewModel.ReversePathCommand);

                        IInvokeProvider provider = (IInvokeProvider)new MenuItemAutomationPeer(reverse).GetPattern(PatternInterface.Invoke);
                        provider.Invoke();
                        SettleLayout(window);
                        snapshotField.SetValue(bridge, TrainPathSnapshot.Empty);
                        viewModel.Start();
                        pathActions.IsSubmenuOpen = true;
                        SettleLayout(window);

                        Assert.AreEqual((true, true, false, 1, true, false), (correctMenu, enabled, duplicateButton, invocations, reverse.IsVisible, reverse.IsEnabled));
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(30, false, false, "Basic wait (30 s)")]
        [DataRow(31725, true, false, "Wait until 17:25")]
        [DataRow(61234, false, true, "Imported operation code 61234 is not editable here; clear it or preserve it unchanged.")]
        public void WhenWaitIsClearOnlyOrUnknownThenInspectorShowsCommittedValueAndOffersClear(int code, bool repairMode, bool canSet, string expectedSummary)
        {
            Window window = null;
            try
            {
                int invocations = 0;
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => invocations++,
                    () => { }, () => { }, _ => { }, () => { }, () => { });
                typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge,
                    TrainPathSnapshot.Empty with
                    {
                        Nodes = [new TrainPathNodeRow(0, global::FreeTrainSimulator.Common.PathNodeType.Via, false, 1, -1, -1, code, null)],
                        SelectedNodeIndex = 0,
                        CanSetSelectedWaitPoint = canSet,
                        CanClearSelectedWaitPoint = true,
                        IsRepairMode = repairMode,
                    });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 320, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ((Expander)view.FindName("NodeDetailsExpander")).IsExpanded = true;
                        SettleLayout(window);
                        TextBlock summary = (TextBlock)view.FindName("ReadOnlyWaitOperationText");
                        ComboBox selector = (ComboBox)view.FindName("WaitOperationSelector");
                        object clear = viewModel.WaitOperationOptions.Single(option => option.OperationType == WaitOperationType.None);
                        Assert.IsFalse(((TextBox)view.FindName("WaitTimeEditor")).IsVisible);
                        Assert.IsFalse(((TextBox)view.FindName("WaitHourEditor")).IsVisible);
                        Assert.IsTrue(summary.IsVisible);
                        Assert.AreEqual(expectedSummary, summary.Text);
                        Assert.AreEqual(code, viewModel.SelectedNode.WaitTime);
                        Assert.AreEqual(0, invocations, "Inspecting the operation must not submit an edit.");
                        Assert.IsTrue(selector.Focus());
                        selector.IsDropDownOpen = true;
                        SettleLayout(window);
                        Assert.IsTrue(((ComboBoxItem)selector.ItemContainerGenerator.ContainerFromItem(clear)).IsVisible);
                        Assert.IsFalse(((ComboBoxItem)selector.ItemContainerGenerator.ContainerFromIndex(0)).IsVisible);
                        selector.IsDropDownOpen = false;
                        selector.SelectedItem = clear;
                        Assert.AreEqual(0, invocations);
                        PressWaitKey(selector, Key.Escape);
                        Assert.AreNotSame(clear, selector.SelectedItem);
                        Assert.AreEqual(0, invocations);
                        selector.SelectedItem = clear;
                        PressWaitKey(selector, Key.Enter);
                        Assert.AreEqual(1, invocations);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenWaitFieldsAreEditedThenOnlyAnAcceptedValidDraftIsSubmitted()
        {
            Window window = null;
            try
            {
                int invocations = 0;
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => invocations++,
                    () => { }, () => { }, _ => { }, () => { }, () => { });
                typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge,
                    TrainPathSnapshot.Empty with
                    {
                        Nodes = [new TrainPathNodeRow(0, global::FreeTrainSimulator.Common.PathNodeType.Via | global::FreeTrainSimulator.Common.PathNodeType.Wait,
                            true, 1, -1, -1, 30700, null)],
                        SelectedNodeIndex = 0,
                        CanSetSelectedWaitPoint = true,
                        CanClearSelectedWaitPoint = true,
                    });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler,
                    TrainPathToolWindowViewModel.EditorTabIndex))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);

                        Assert.IsTrue(((Expander)view.FindName("NodeDetailsExpander")).IsExpanded);
                        ComboBox selector = (ComboBox)view.FindName("WaitOperationSelector");
                        TextBox hour = (TextBox)view.FindName("WaitHourEditor");
                        TextBox minute = (TextBox)view.FindName("WaitMinuteEditor");
                        Assert.AreEqual(("07", "00"), (hour.Text, minute.Text));
                        Assert.AreEqual((TextAlignment.Right, TextAlignment.Right), (hour.TextAlignment, minute.TextAlignment));
                        Assert.IsTrue(selector.Focus());
                        selector.SelectedIndex = 0;
                        Assert.IsTrue(((ListView)view.FindName("PathNodesList")).Focus());
                        Assert.AreEqual(0, invocations);
                        Assert.AreEqual(WaitOperationType.WaitUntil, viewModel.SelectedWaitOperationType);

                        Assert.IsTrue(hour.Focus());
                        hour.Text = "18";
                        Assert.IsTrue(minute.Focus());
                        Assert.AreEqual(0, invocations, "Moving between fields must not commit a partial operation.");
                        minute.Text = "99";
                        PressWaitKey(minute, Key.Enter);
                        Assert.AreEqual(0, invocations);
                        Assert.IsTrue(viewModel.StatusMessage.Contains("0 to 59", StringComparison.Ordinal));
                        PressWaitKey(minute, Key.Escape);
                        Assert.AreEqual(("07", "00"), (hour.Text, minute.Text));

                        hour.Text = "9";
                        minute.Text = "4";
                        PressWaitKey(minute, Key.Enter);
                        Assert.AreEqual(1, invocations);
                        Assert.AreEqual(("09", "04"), (hour.Text, minute.Text));
                        PressWaitKey(minute, Key.Enter);
                        Assert.AreEqual(1, invocations);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        [Timeout(15000, CooperativeCancellation = true)]
        public async Task WhenHornIsAddedAndClearedFromTheInspectorThenEachChangeIsUndoable()
        {
            using (SeparatedPassingFixture fixture = await SeparatedPassingFixture.CreateAsync().ConfigureAwait(true))
            {
                using (PathEditor editor = new PathEditor(fixture.Content))
                {
                    PathModel source = SeparatedPassingFixture.CreateMain();
                    Assert.IsTrue(await editor.InitializePathAsync(source, TestContext.CancellationToken).ConfigureAwait(true));
                    int nodeIndex = SeparatedPassingFixture.Index(source, 4);
                    editor.SelectAuthoredNode(nodeIndex);
                    Queue<Action> commands = new Queue<Action>();
                    TrainPathToolWindow bridge = new TrainPathToolWindow(() => editor, () => null, commands.Enqueue,
                        () => { }, () => { }, _ => { }, () => { }, () => { }) { Active = true };
                    bridge.RefreshSnapshot();
                    using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                    {
                        using (TrainPathToolWindowViewModel model = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                        {
                            model.Start();
                            TrainPathToolView view = new TrainPathToolView { DataContext = model };
                            Window window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                            try
                            {
                                window.Show();
                                SettleLayout(window);
                                DrainCommands(commands);
                                ComboBox operation = (ComboBox)view.FindName("WaitOperationSelector");
                                ComboBox pattern = (ComboBox)view.FindName("HornPatternEditor");
                                TextBox duration = (TextBox)view.FindName("HornDurationEditor");
                                object clear = model.WaitOperationOptions.Single(option => option.OperationType == WaitOperationType.None);
                                Assert.AreSame(clear, operation.SelectedItem);
                                Assert.IsTrue(operation.Focus());
                                operation.IsDropDownOpen = true;
                                SettleLayout(window);
                                Assert.IsTrue(((ComboBoxItem)operation.ItemContainerGenerator.ContainerFromItem(clear)).IsVisible);
                                operation.IsDropDownOpen = false;
                                PressWaitKey(operation, Key.Enter);
                                Assert.IsEmpty(commands, "Accepting the existing empty state must not queue an edit.");

                                operation.SelectedItem = model.WaitOperationOptions.Single(option => option.OperationType == WaitOperationType.JoinSplit);
                                PressWaitKey(operation, Key.Enter);
                                DrainCommands(commands);
                                model.Start();
                                Assert.AreEqual(60001, model.SelectedNode.WaitTime);
                                operation.SelectedItem = model.WaitOperationOptions.Single(option => option.OperationType == WaitOperationType.Horn);
                                SettleLayout(window);
                                Assert.IsTrue(duration.IsVisible);
                                Assert.IsTrue(pattern.Focus());
                                ToggleButton toggle = Descendants(pattern).OfType<ToggleButton>().Single();
                                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                                Assert.AreEqual(WaitOperationType.Horn, model.SelectedWaitOperationType);
                                Assert.IsTrue(pattern.IsVisible);
                                IExpandCollapseProvider popup = (IExpandCollapseProvider)new ComboBoxAutomationPeer(pattern).GetPattern(PatternInterface.ExpandCollapse);
                                popup.Expand();
                                SettleLayout(window);
                                Assert.IsTrue(pattern.IsDropDownOpen);
                                pattern.SelectedIndex = 1;
                                popup.Collapse();
                                SettleLayout(window);
                                Assert.IsFalse(duration.IsVisible);
                                Assert.IsEmpty(commands);

                                Assert.IsTrue(((ListView)view.FindName("PathNodesList")).Focus());
                                Assert.HasCount(1, commands);
                                DrainCommands(commands);
                                Assert.AreEqual(60021, bridge.CaptureTrainPathSnapshot().Nodes[nodeIndex].WaitTime);

                                model.Start();
                                SettleLayout(window);
                                Assert.IsTrue(operation.Focus());
                                operation.SelectedItem = clear;
                                Assert.IsEmpty(commands);
                                Assert.IsTrue(((ListView)view.FindName("PathNodesList")).Focus());
                                Assert.HasCount(1, commands);
                                DrainCommands(commands);
                                Assert.IsNull(bridge.CaptureTrainPathSnapshot().Nodes[nodeIndex].WaitTime);

                                Assert.IsTrue(editor.Undo());
                                bridge.RefreshSnapshot();
                                Assert.AreEqual(60021, bridge.CaptureTrainPathSnapshot().Nodes[nodeIndex].WaitTime);
                                Assert.IsTrue(editor.Undo());
                                bridge.RefreshSnapshot();
                                Assert.AreEqual(60001, bridge.CaptureTrainPathSnapshot().Nodes[nodeIndex].WaitTime);
                            }
                            finally
                            {
                                window.Close();
                            }
                        }
                    }
                }
            }
        }

        private static void PressWaitKey(Control editor, Key key)
            => editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, key)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent,
            });

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false, Visibility.Collapsed)]
        [DataRow(true, Visibility.Visible)]
        public void WhenRepairModeBindingIsUnavailableThenTheBannerDoesNotFlash(bool repairMode, Visibility expected)
        {
            Window window = null;
            try
            {
                TrainPathToolView view = new TrainPathToolView();
                window = new Window { Content = view, Width = 520, Height = 520, ShowInTaskbar = false };
                window.Show();
                SettleLayout(window);
                TextBlock banner = Descendants(view).OfType<TextBlock>().Single(element => element.Text.StartsWith("Repair mode:", StringComparison.Ordinal));
                Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge,
                    TrainPathSnapshot.Empty with { IsRepairMode = repairMode });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        viewModel.Start();
                        view.DataContext = viewModel;
                        SettleLayout(window);

                        Assert.AreEqual(expected, banner.Visibility);

                        view.DataContext = null;
                        SettleLayout(window);

                        Assert.AreEqual(Visibility.Collapsed, banner.Visibility);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenMetadataIsEditedAgainAfterEnterThenLeavingTheEditorCommitsTheLatestText()
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        TrainPathToolView view = new TrainPathToolView() { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 520, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        Grid pathsLayout = (Grid)view.FindName("PathsLayout");
                        DockPanel details = (DockPanel)view.FindName("PathDetailsPanel");
                        GridSplitter splitter = (GridSplitter)view.FindName("PathDetailsSplitter");
                        Assert.AreEqual(Visibility.Collapsed, details.Visibility);
                        Assert.AreEqual(Visibility.Collapsed, splitter.Visibility);
                        Assert.AreEqual(pathsLayout.ActualHeight, pathsLayout.RowDefinitions[0].ActualHeight, 0.1);

                        FieldInfo snapshot = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                        snapshot.SetValue(bridge, TrainPathSnapshot.Empty with { SelectedPathId = PathEditor.NewPathId });
                        viewModel.Start();
                        SettleLayout(window);
                        Assert.IsTrue(details.IsVisible);
                        Assert.IsTrue(splitter.IsVisible);
                        Assert.IsTrue(pathsLayout.RowDefinitions[2].ActualHeight > 0);

                        TextBox editor = Descendants(view).OfType<TextBox>().Single(element => AutomationProperties.GetName(element) == "Path name");
                        TextBox nextEditor = Descendants(view).OfType<TextBox>().Single(element => AutomationProperties.GetName(element) == "Path start");
                        Assert.IsTrue(editor.Focus());
                        editor.Text = "First name";
                        editor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor), Environment.TickCount, Key.Enter)
                        {
                            RoutedEvent = Keyboard.PreviewKeyDownEvent,
                        });
                        Assert.AreEqual("First name", viewModel.PathName);
                        Assert.IsTrue(editor.IsKeyboardFocusWithin);

                        editor.Text = "Latest name";
                        Assert.IsTrue(nextEditor.Focus());

                        Assert.AreEqual("Latest name", viewModel.PathName);

                        snapshot.SetValue(bridge, TrainPathSnapshot.Empty);
                        viewModel.Start();
                        SettleLayout(window);
                        Assert.AreEqual(Visibility.Collapsed, details.Visibility);
                        Assert.AreEqual(Visibility.Collapsed, splitter.Visibility);
                        Assert.AreEqual(pathsLayout.ActualHeight, pathsLayout.RowDefinitions[0].ActualHeight, 0.1);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(220)]
        [DataRow(520)]
        public void WhenPathHeaderFilterIsUsedThenTheLowerRowRetainsSearchUntilClearedAndToggled(int width)
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge,
                            TrainPathSnapshot.Empty with
                            {
                                Paths = [
                                    new TrainPathListRow("path", "Morning service", global::FreeTrainSimulator.Models.Content.PathValidationState.NotValidated),
                                    new TrainPathListRow("other", "Evening service", global::FreeTrainSimulator.Models.Content.PathValidationState.NotValidated)],
                                SelectedPathId = "path",
                            });
                        viewModel.Start();
                        TrainPathListItemViewModel path = viewModel.Paths.Single(item => item.Id == "path");
                        TrainPathListItemViewModel otherPath = viewModel.Paths.Single(item => item.Id == "other");
                        TrainPathToolView view = new TrainPathToolView() { DataContext = viewModel };
                        window = new Window { Content = view, Width = width, Height = 520, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ColumnFilterHeader header = Descendants(view).OfType<ColumnFilterHeader>().Single();
                        TextBox filter = Descendants(header).OfType<TextBox>().Single();
                        Button lens = Descendants(header).OfType<Button>().Single(element => AutomationProperties.GetName(element) == "Toggle column filter");
                        Button clear = Descendants(header).OfType<Button>().Single(element => AutomationProperties.GetName(element) == "Clear column filter");
                        TextBlock caption = Descendants(header).OfType<TextBlock>().Single(element => element.Text == "Name");
                        Assert.IsFalse(filter.IsVisible);
                        InvokeButton(lens, window);
                        Assert.IsTrue(filter.IsVisible);
                        Assert.IsTrue(filter.IsKeyboardFocusWithin);
                        Assert.IsGreaterThanOrEqualTo(caption.TranslatePoint(new Point(0, caption.ActualHeight), header).Y, filter.TranslatePoint(new Point(), header).Y);
                        Assert.IsTrue(caption.IsVisible);

                        filter.Text = "mOrNiNg";
                        SettleLayout(window);
                        Assert.AreEqual("mOrNiNg", viewModel.SearchText);
                        Assert.IsTrue(path.IsVisible);
                        Assert.IsFalse(otherPath.IsVisible);
                        TextBox metadata = Descendants(view).OfType<TextBox>().Single(element => AutomationProperties.GetName(element) == "Path name");
                        Assert.IsTrue(metadata.Focus());
                        Assert.IsTrue(filter.IsVisible);
                        Assert.AreEqual("Name", caption.Text);
                        InvokeButton(lens, window);
                        Assert.IsTrue(filter.IsVisible);
                        viewModel.Start();
                        view.DataContext = null;
                        SettleLayout(window);
                        view.DataContext = viewModel;
                        window.Width = 180;
                        SettleLayout(window);
                        window.Width = width;
                        SettleLayout(window);

                        Assert.AreEqual("mOrNiNg", filter.Text);
                        Assert.IsTrue(filter.IsVisible);
                        Assert.AreEqual("Name", caption.Text);
                        Assert.AreSame(path, viewModel.SelectedPath);
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Paths));
                        Assert.AreSame(path, list.SelectedItem);
                        ListViewItem row = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(path);
                        TextBlock selectedName = Descendants(row).OfType<TextBlock>().Single(element => element.Text == "Morning service");
                        CheckBox compare = Descendants(row).OfType<CheckBox>().Single();
                        Assert.AreEqual(FontWeights.SemiBold, selectedName.FontWeight);
                        Assert.AreEqual(FontWeights.Normal, compare.FontWeight);
                        ListViewItem otherRow = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(otherPath);
                        Assert.AreEqual(Visibility.Collapsed, otherRow.Visibility);

                        InvokeButton(clear, window);
                        Assert.AreEqual(string.Empty, viewModel.SearchText);
                        Assert.IsTrue(otherPath.IsVisible);
                        Assert.AreEqual(Visibility.Visible, otherRow.Visibility);
                        Assert.IsTrue(filter.IsVisible);
                        InvokeButton(lens, window);
                        Assert.IsFalse(filter.IsVisible);
                        Assert.AreEqual("Name", caption.Text);
                        Assert.IsTrue(caption.IsVisible);
                        Assert.AreSame(path, viewModel.SelectedPath);
                        Assert.AreSame(path, list.SelectedItem);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenAColumnIsNotSearchableThenItReservesTheSharedFilterRowWithoutAnEditor()
        {
            Window window = null;
            try
            {
                ColumnFilterHeader searchable = new ColumnFilterHeader() { Caption = "Name", IsSearchable = true, IsFilterRowVisible = true };
                ColumnFilterHeader reserved = new ColumnFilterHeader() { Caption = "Status", IsSearchable = false, IsFilterRowVisible = true };
                StackPanel panel = new StackPanel();
                panel.Children.Add(searchable);
                panel.Children.Add(reserved);
                window = new Window { Content = panel, Width = 220, Height = 160, ShowInTaskbar = false };
                window.Show();
                SettleLayout(window);

                Assert.AreEqual(searchable.ActualHeight, reserved.ActualHeight);
                Assert.IsFalse(Descendants(reserved).OfType<TextBox>().Single().IsVisible);
                Assert.DoesNotContain(button => button.IsVisible, Descendants(reserved).OfType<Button>());
                double expandedHeight = reserved.ActualHeight;
                reserved.IsFilterRowVisible = false;
                SettleLayout(window);
                Assert.IsLessThan(expandedHeight, reserved.ActualHeight);
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenAnUnselectedPathHasUnsavedChangesThenOnlyTheAsteriskMarksIt()
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        TrainPathListItemViewModel path = new TrainPathListItemViewModel("dirty", "Unsaved path", global::FreeTrainSimulator.Models.Content.PathValidationState.NotValidated, true);
                        viewModel.Paths.Add(path);
                        TrainPathToolView view = new TrainPathToolView() { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 520, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Paths));
                        ListViewItem row = (ListViewItem)list.ItemContainerGenerator.ContainerFromItem(path);
                        TextBlock name = Descendants(row).OfType<TextBlock>().Single(element => element.Text == "Unsaved path");
                        TextBlock marker = Descendants(row).OfType<TextBlock>().Single(element => element.Text == " *");

                        Assert.AreEqual(FontWeights.Normal, name.FontWeight);
                        Assert.IsTrue(marker.IsVisible);

                        viewModel.UserSelectPath(path);
                        SettleLayout(window);

                        Assert.AreEqual(FontWeights.SemiBold, name.FontWeight);
                        Assert.AreEqual(FontWeights.Normal, marker.FontWeight);
                        Assert.IsTrue(marker.IsVisible);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(true, "✓", "Valid path node")]
        [DataRow(false, "⚠", "Invalid path node")]
        public void WhenPathNodesAreDisplayedThenValidityHasItsOwnColumn(bool valid, string expectedSymbol, string expectedName)
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        viewModel.Nodes.Add(new TrainPathNodeItemViewModel(new TrainPathNodeRow(0, global::FreeTrainSimulator.Common.PathNodeType.Via, valid, 1, -1, -1, null, valid ? null : "Off track")));
                        viewModel.SelectedTabIndex = TrainPathToolWindowViewModel.EditorTabIndex;
                        TrainPathToolView view = new TrainPathToolView() { DataContext = viewModel };
                        window = new Window { Content = view, Width = 320, Height = 520, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Nodes));
                        GridView grid = (GridView)list.View;
                        ListViewItem row = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                        TextBlock status = Descendants(row).OfType<TextBlock>().Single(element => AutomationProperties.GetName(element) == expectedName);

                        Assert.HasCount(3, grid.Columns);
                        Assert.AreEqual("Type", grid.Columns[2].Header);
                        Assert.AreEqual(expectedSymbol, status.Text);
                        Assert.IsTrue(status.IsVisible);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(320)]
        [DataRow(520)]
        public void WhenIssuesTabIsOpenThenTheListAndSelectedMessageRemainVisible(int width)
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        TrainPathDiagnosticItemViewModel issue = new TrainPathDiagnosticItemViewModel(new TrainPathDiagnosticRow(
                            global::FreeTrainSimulator.Runtime.Track.PathRouteDiagnosticSeverity.Error,
                            global::FreeTrainSimulator.Runtime.Track.PathRouteDiagnosticCode.AnchorNotOnTrack,
                            "The selected node is off track.", 0, -1, -1, "Move the node onto track.", true));
                        viewModel.Diagnostics.Add(issue);
                        viewModel.SelectedTabIndex = TrainPathToolWindowViewModel.IssuesTabIndex;
                        TrainPathToolView view = new TrainPathToolView() { DataContext = viewModel };
                        window = new Window { Content = view, Width = width, Height = 400, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ListView list = (ListView)view.FindName("DiagnosticList");
                        TextBlock message = (TextBlock)view.FindName("DiagnosticMessageLabel");
                        Assert.IsFalse(message.IsVisible);

                        list.SelectedItem = issue;
                        SettleLayout(window);

                        Assert.AreSame(issue, viewModel.SelectedDiagnostic);
                        Assert.IsGreaterThanOrEqualTo(40, list.ActualHeight);
                        Assert.IsTrue(message.IsVisible);
                        Assert.IsGreaterThanOrEqualTo(list.TranslatePoint(new Point(0, list.ActualHeight), view).Y, message.TranslatePoint(new Point(), view).Y);
                        Assert.Contains(element => element.Text == issue.Message && element.IsVisible, Descendants(view).OfType<TextBlock>());
                        Assert.Contains(element => Equals(element.Content, "Repair node") && element.IsVisible, Descendants(view).OfType<Button>());
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenNodeRowsAreSelectedScrolledAndRefreshedThenRenderedIndexesMatchTheirPositions()
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                    {
                        TrainPathSnapshot snapshot = TrainPathSnapshot.Empty with
                        {
                            Nodes = System.Collections.Immutable.ImmutableArray.CreateRange(Enumerable.Range(0, 112).Select(index =>
                                new TrainPathNodeRow(index, global::FreeTrainSimulator.Common.PathNodeType.Via, true, 10, index + 1, -1, null, null))),
                        };
                        typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge, snapshot);
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView() { DataContext = viewModel };
                        window = new Window { Content = view, Width = 320, Height = 520, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Nodes));

                        foreach (int selectedIndex in new[] { 10, 100, 101, 109, 110, 111, 51, 0 })
                        {
                            list.ScrollIntoView(viewModel.Nodes[selectedIndex]);
                            SettleLayout(window);
                            list.SelectedItem = viewModel.Nodes[selectedIndex];
                            snapshot = snapshot with { SelectedNodeIndex = selectedIndex };
                            typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(bridge, snapshot);
                            viewModel.Start();
                            window.Width = selectedIndex % 2 == 0 ? 520 : 320;
                            SettleLayout(window);

                            Assert.AreSequenceEqual(Enumerable.Range(0, 112).ToArray(), viewModel.Nodes.Select(node => node.Index).ToArray());
                            foreach (ListViewItem row in Descendants(list).OfType<ListViewItem>())
                            {
                                TrainPathNodeItemViewModel node = (TrainPathNodeItemViewModel)row.Content;
                                TextBlock indexCell = Descendants(row).OfType<TextBlock>().Single(text => text.Name == "NodeIndexText");
                                Assert.AreEqual(node.Index.ToString(System.Globalization.CultureInfo.InvariantCulture), indexCell.Text, $"Rendered row {node.Index} after selecting {selectedIndex}");
                                Assert.AreEqual(TextTrimming.CharacterEllipsis, indexCell.TextTrimming);
                                Assert.AreEqual(node.Index, indexCell.ToolTip);
                                TextBlock measured = new TextBlock()
                                {
                                    Text = indexCell.Text,
                                    FontFamily = indexCell.FontFamily,
                                    FontSize = indexCell.FontSize,
                                    FontWeight = indexCell.FontWeight,
                                };
                                measured.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                                Assert.IsGreaterThanOrEqualTo(measured.DesiredSize.Width, indexCell.ActualWidth + 0.5, $"Index {node.Index} needs {measured.DesiredSize.Width} units but has {indexCell.ActualWidth}.");
                            }
                        }
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false)]
        [DataRow(true)]
        public void WhenSavedComparisonCheckboxIsClickedThenPointerPreviewDoesNotSelectOrUnloadEditor(bool selected)
        {
            Window window = null;
            try
            {
                int selections = 0;
                int comparisons = 0;
                TrainPathComparisonRow comparison = new TrainPathComparisonRow("saved", "Saved path", 3, false, false, null, System.Drawing.Color.Empty);
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, action => action(),
                    () => { }, () => { }, _ => selections++, () => selections++, () => { }, null, (id, value) =>
                    {
                        Assert.AreEqual(("saved", true), (id, value));
                        comparisons++;
                        return System.Threading.Tasks.Task.CompletedTask;
                    });
                bridge.UpdateComparisons([comparison]);
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        TrainPathListItemViewModel path = new TrainPathListItemViewModel("saved", "Saved path", PathValidationState.Valid, true);
                        path.UpdateComparison(comparison);
                        viewModel.Paths.Add(path);
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Paths));
                        if (selected)
                            viewModel.UserSelectPath(path);
                        SettleLayout(window);
                        selections = 0;
                        CheckBox toggle = Descendants(list).OfType<CheckBox>().Single(element => element.Name == "SavedPathComparisonToggle");
                        Border swatch = (Border)toggle.Content;

                        swatch.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent });
                        typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(toggle, null);
                        SettleLayout(window);

                        Assert.AreEqual((0, 1, selected), (selections, comparisons, ReferenceEquals(path, viewModel.SelectedPath)));
                        Assert.AreEqual(selected, ReferenceEquals(path, list.SelectedItem));
                        Assert.IsTrue(path.HasUnsavedChanges);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenComparisonClickAwaitsOwnerThenSelectionAndSwatchChangeOnlyWithAuthoritativeSnapshot()
        {
            Window window = null;
            System.Threading.Tasks.TaskCompletionSource completion = new System.Threading.Tasks.TaskCompletionSource(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                int comparisons = 0;
                TrainPathComparisonRow initial = new TrainPathComparisonRow("saved", "Saved path", 4, false, false, null, System.Drawing.Color.Empty);
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, action => action(),
                    () => { }, () => { }, _ => Assert.Fail("Comparison must not load the editor."), () => Assert.Fail("Comparison must not unload the editor."), () => { }, null,
                    (_, _) => { comparisons++; return completion.Task; });
                bridge.UpdateComparisons([initial]);
                FieldInfo snapshotField = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                TrainPathSnapshot snapshot = TrainPathSnapshot.Empty with
                {
                    Paths = [new TrainPathListRow("saved", "Saved path", global::FreeTrainSimulator.Models.Content.PathValidationState.Valid, true)],
                    Comparisons = [initial],
                };
                snapshotField.SetValue(bridge, snapshot);
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        viewModel.Start();
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        TrainPathListItemViewModel path = viewModel.Paths.Single();
                        CheckBox toggle = Descendants(view).OfType<CheckBox>().Single(element => element.Name == "SavedPathComparisonToggle");
                        TextBlock validity = Descendants(view).OfType<TextBlock>().Single(element => element.Name == "PathValidityIndicator");
                        ListView list = Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, viewModel.Paths));
                        GridView grid = (GridView)list.View;
                        grid.Columns[0].Width = 80;
                        grid.Columns[1].Width = 120;
                        SettleLayout(window);

                        GridViewColumnHeader validityHeader = Descendants(list).OfType<GridViewColumnHeader>().Single(header => ReferenceEquals(header.Column, grid.Columns[0]));
                        GridViewColumnHeader compareHeader = Descendants(list).OfType<GridViewColumnHeader>().Single(header => ReferenceEquals(header.Column, grid.Columns[1]));
                        Assert.AreEqual(validityHeader.TranslatePoint(new Point(validityHeader.ActualWidth / 2, 0), list).X,
                            validity.TranslatePoint(new Point(validity.ActualWidth / 2, 0), list).X, 2);
                        Assert.AreEqual(compareHeader.TranslatePoint(new Point(compareHeader.ActualWidth / 2, 0), list).X,
                            toggle.TranslatePoint(new Point(toggle.ActualWidth / 2, 0), list).X, 2);
                        double fullToggleWidth = toggle.ActualWidth;
                        grid.Columns[1].Width = 50;
                        SettleLayout(window);
                        double columnLeft = compareHeader.TranslatePoint(new Point(), list).X;
                        double toggleLeft = toggle.TranslatePoint(new Point(), list).X;
                        Assert.AreEqual(fullToggleWidth, toggle.ActualWidth, 1);
                        Assert.IsGreaterThanOrEqualTo(columnLeft, toggleLeft);
                        Assert.IsLessThanOrEqualTo(columnLeft + compareHeader.ActualWidth, toggleLeft + toggle.ActualWidth);

                        typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(toggle, null);
                        SettleLayout(window);

                        Assert.AreEqual((1, false, true), (comparisons, path.IsCompared, path.HasUnsavedChanges));
                        Assert.AreSame(Brushes.Transparent, path.ComparisonBrush);
                        Assert.IsNull(viewModel.SelectedPath);
                        System.Drawing.Color color = System.Drawing.Color.FromArgb(230, 159, 0);
                        TrainPathComparisonRow authoritative = new TrainPathComparisonRow("saved", "Saved path", 4, true, false, null, color);
                        snapshotField.SetValue(bridge, snapshot with { Comparisons = [authoritative] });
                        completion.SetResult();
                        viewModel.Start();
                        SettleLayout(window);

                        Assert.AreSame(path, viewModel.Paths.Single());
                        Assert.AreEqual((true, true, true), (path.IsCompared, toggle.IsChecked == true, path.HasUnsavedChanges));
                        SolidColorBrush brush = (SolidColorBrush)path.ComparisonBrush;
                        Assert.AreEqual(Color.FromArgb(color.A, color.R, color.G, color.B), brush.Color);
                        Assert.IsTrue(brush.IsFrozen);
                        Assert.AreSame(brush, ((Border)toggle.Content).Background);
                        Assert.AreEqual(path.ComparisonStatus, AutomationProperties.GetHelpText(toggle));
                        Assert.IsNull(viewModel.SelectedPath);
                    }
                }
            }
            finally
            {
                completion.TrySetResult();
                window?.Close();
            }
        }

        private static readonly bool[] expectedtruefalse = new[] { true, false };

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        public void WhenSavedComparisonCheckboxIsRapidlyCheckedAndUncheckedThenBothActualStatesAreQueuedBeforeSnapshotRefresh()
        {
            Window window = null;
            try
            {
                Queue<Action> commands = new Queue<Action>();
                List<bool> requested = new List<bool>();
                TrainPathComparisonRow comparison = new TrainPathComparisonRow("saved", "Saved path", 4, false, false, null, System.Drawing.Color.Empty);
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, commands.Enqueue,
                    () => { }, () => { }, _ => Assert.Fail("Comparison must not load the editor."),
                    () => Assert.Fail("Comparison must not unload the editor."), () => { }, null,
                    (_, selected) => { requested.Add(selected); return System.Threading.Tasks.Task.CompletedTask; });
                bridge.UpdateComparisons([comparison]);
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    using (TrainPathToolWindowViewModel viewModel = new TrainPathToolWindowViewModel(bridge, scheduler))
                    {
                        TrainPathListItemViewModel path = new TrainPathListItemViewModel("saved", "Saved path", global::FreeTrainSimulator.Models.Content.PathValidationState.Valid, true);
                        path.UpdateComparison(comparison);
                        viewModel.Paths.Add(path);
                        TrainPathToolView view = new TrainPathToolView { DataContext = viewModel };
                        window = new Window { Content = view, Width = 520, Height = 700, ShowInTaskbar = false };
                        window.Show();
                        SettleLayout(window);
                        CheckBox toggle = Descendants(view).OfType<CheckBox>().Single(element => element.Name == "SavedPathComparisonToggle");
                        MethodInfo click = typeof(CheckBox).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);

                        click.Invoke(toggle, null);
                        bool firstState = toggle.IsChecked == true;
                        click.Invoke(toggle, null);
                        bool secondState = toggle.IsChecked == true;
                        commands.Dequeue()();
                        commands.Dequeue()();

                        Assert.AreSequenceEqual(expectedtruefalse, requested);
                        Assert.AreEqual((true, false, false, true, null), (firstState, secondState, path.IsCompared, path.HasUnsavedChanges, viewModel.SelectedPath));
                        Assert.AreSame(Brushes.Transparent, path.ComparisonBrush);
                    }
                }
            }
            finally
            {
                window?.Close();
            }
        }

        [TestMethod]
        [Timeout(15000, CooperativeCancellation = true)]
        [DataRow(false)]
        [DataRow(true)]
        public void WhenPathEditorListShrinksThenTheSelectedRowRemainsInTheViewport(bool nodes)
        {
            Window window = null;
            try
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                FieldInfo snapshot = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                const int selectedIndex = 8;
                TrainPathSnapshot initial = TrainPathSnapshot.Empty with
                {
                    Paths = Enumerable.Range(0, 30).Select(index => new TrainPathListRow($"path{index}", $"Path {index}", PathValidationState.NotValidated)).ToImmutableArray(),
                    Nodes = Enumerable.Range(0, 30).Select(index => new TrainPathNodeRow(index, PathNodeType.Via, true, 1, -1, -1, null, null)).ToImmutableArray(),
                    SelectedPathId = nodes ? "path8" : null,
                    SelectedNodeIndex = nodes ? selectedIndex : -1,
                };
                snapshot.SetValue(bridge, initial);
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                using (TrainPathToolWindowViewModel model = new TrainPathToolWindowViewModel(bridge, scheduler))
                {
                    model.Start();
                    model.SelectedTabIndex = nodes ? TrainPathToolWindowViewModel.EditorTabIndex : TrainPathToolWindowViewModel.PathsTabIndex;
                    TrainPathToolView view = new TrainPathToolView { DataContext = model };
                    Expander details = (Expander)view.FindName("NodeDetailsExpander");
                    if (nodes)
                        details.IsExpanded = false;
                    window = new Window { Content = view, Width = 520, Height = 520, ShowInTaskbar = false };
                    window.Show();
                    SettleLayout(window);

                    ListView list = nodes ? (ListView)view.FindName("PathNodesList") :
                        Descendants(view).OfType<ListView>().Single(element => ReferenceEquals(element.ItemsSource, model.Paths));
                    ScrollViewer scrollViewer = Descendants(list).OfType<ScrollViewer>().Single(element => ReferenceEquals(element.TemplatedParent, list));
                    ScrollContentPresenter viewport = Descendants(scrollViewer).OfType<ScrollContentPresenter>().Single(element => ReferenceEquals(element.TemplatedParent, scrollViewer));
                    ListViewItem row = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(selectedIndex);
                    Assert.IsNotNull(row, "The target row should be visible before the list shrinks.");
                    double previousRowBottom = row.TranslatePoint(new Point(0, row.ActualHeight), viewport).Y;
                    Assert.IsGreaterThanOrEqualTo(-0.5, previousRowBottom - row.ActualHeight);
                    Assert.IsLessThanOrEqualTo(viewport.ActualHeight + 0.5, previousRowBottom);

                    if (nodes)
                        details.IsExpanded = true;
                    else
                    {
                        snapshot.SetValue(bridge, initial with { SelectedPathId = "path8" });
                        model.Start();
                    }
                    SettleLayout(window);

                    Assert.IsLessThan(previousRowBottom, viewport.ActualHeight, "The old row position no longer fits.");
                    Assert.AreEqual(selectedIndex, list.SelectedIndex);
                    row = (ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(selectedIndex);
                    Assert.IsNotNull(row, "The selected row must be realized after scrolling.");
                    double top = row.TranslatePoint(new Point(), viewport).Y;
                    Assert.IsGreaterThanOrEqualTo(-0.5, top);
                    Assert.IsLessThanOrEqualTo(viewport.ActualHeight + 0.5, top + row.ActualHeight);
                }
            }
            finally
            {
                window?.Close();
            }
        }

        private static void InvokeButton(Button button, Window window)
        {
            IInvokeProvider provider = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
            provider.Invoke();
            SettleLayout(window);
        }

        private static void SettleLayout(Window window)
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                yield return child;
                foreach (DependencyObject descendant in Descendants(child))
                    yield return descendant;
            }
        }
    }
}
