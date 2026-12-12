using System;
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
using System.Windows.Threading;

using AvalonDock;
using AvalonDock.Layout;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Models.Content;
using FreeTrainSimulator.Toolbox;
using FreeTrainSimulator.Toolbox.Dialogs;
using FreeTrainSimulator.Toolbox.PathEditing;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;
using FreeTrainSimulator.Toolbox.Views;

using GetText;
using GetText.Wpf;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Toolbox.Hosting
{
    public sealed partial class ToolboxSessionTests
    {
        [STATestMethod]
        [DoNotParallelize]
        public void WhenPathToolbarsRefreshThenAccessibleLabelsAndTooltipsFollowTheCatalog()
        {
            using (LocalizationCatalogScope catalogScope = new LocalizationCatalogScope())
            {
                using (TrainPathToolView editor = new TrainPathToolView())
                {
                    PathChartToolView chart = new PathChartToolView();
                    (Button Button, string Label)[] commands =
                    [
                        ((Button)editor.FindName("NewPathButton"), "New path"),
                        ((Button)editor.FindName("SavePathButton"), "Save path"),
                        ((Button)editor.FindName("UndoPathButton"), "Undo"),
                        ((Button)editor.FindName("RedoPathButton"), "Redo"),
                        ((Button)chart.FindName("ShowOnMapButton"), "Show on Map"),
                        ((Button)chart.FindName("ResetChartViewButton"), "Reset View"),
                ];
                    foreach ((_, string label) in commands)
                        catalogScope.Catalog.Translations[label] = ["Translated " + label];
                    catalogScope.Catalog.Translations["Path actions"] = ["Translated actions"];

                    editor.RefreshLocalization();
                    chart.RefreshLocalization();
                    PumpMenuBindings();

                    foreach ((Button button, string label) in commands)
                    {
                        Assert.AreEqual("Translated " + label, AutomationProperties.GetName(button));
                        Assert.AreEqual("Translated " + label, button.ToolTip);
                    }
                    MenuItem pathActions = (MenuItem)editor.FindName("PathActionsMenuItem");
                    Assert.AreEqual("Translated actions", AutomationProperties.GetName(pathActions));
                    Assert.StartsWith("Translated actions", (string)pathActions.Header, StringComparison.Ordinal);
                }
            }
        }

        [STATestMethod]
        [DoNotParallelize]
        public void WhenPathWorkflowLabelsExpandThenActionsWrapInANarrowPane()
        {
            using (LocalizationCatalogScope catalogScope = new LocalizationCatalogScope())
            using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
            {
                TrainPathToolWindow bridge = new TrainPathToolWindow(() => null, () => null, _ => { }, () => { }, () => { }, _ => { }, () => { }, () => { });
                FieldInfo snapshot = typeof(TrainPathToolWindow).GetField("snapshot", BindingFlags.Instance | BindingFlags.NonPublic);
                snapshot.SetValue(bridge, TrainPathSnapshot.Empty with { PassingBranchPhase = PassingBranchAuthoringPhase.SelectingRejoin });
                using (TrainPathToolWindowViewModel model = new TrainPathToolWindowViewModel(bridge, scheduler, TrainPathToolWindowViewModel.EditorTabIndex))
                {
                    using (TrainPathToolView editor = new TrainPathToolView { DataContext = model })
                    {
                        model.Start();
                        Window window = new Window { Content = editor, Width = 220, Height = 700, ShowInTaskbar = false };
                        try
                        {
                            window.Show();
                            PumpMenuBindings();
                            Button rejoin = (Button)editor.FindName("RejoinWithPassingViaButton");
                            Button cancel = (Button)editor.FindName("CancelRejoinButton");
                            double originalHeight = rejoin.ActualHeight;
                            const string expanded = "[Řéĵôîñ ţĥé þåššîñĝ ƀřåñçĥ ŵîţĥ ôñé åððîţîôñåļ þåššîñĝ vîå !!!]";
                            catalogScope.Catalog.Translations["Rejoin with one passing via"] = [expanded];
                            catalogScope.Catalog.Translations["Cancel"] = ["[Çåñçéļ !!!]"];
                            catalogScope.Catalog.Translations["Paths"] = ["[Þåţĥš !!!]"];
                            catalogScope.Catalog.Translations["Editor"] = ["[Éðîţôř !!!]"];
                            editor.RefreshLocalization();
                            PumpMenuBindings();
                            window.UpdateLayout();

                            Assert.AreEqual("[Þåţĥš !!!]", ((TabItem)editor.FindName("PathsTab")).Header);
                            Assert.AreEqual("[Éðîţôř !!!]", ((TabItem)editor.FindName("EditorTab")).Header);
                            Assert.AreEqual(expanded, rejoin.Content);
                            Assert.AreEqual(expanded, AutomationProperties.GetName(rejoin));
                            Assert.AreEqual("[Çåñçéļ !!!]", cancel.Content);
                            Assert.AreSame(model.CancelPassingBranchCommand, cancel.Command);
                            Assert.IsTrue(rejoin.IsVisible);
                            Assert.IsTrue(cancel.IsVisible);
                            Assert.IsFalse(((Button)editor.FindName("SetStartButton")).IsVisible);
                            Separator nodeActionsSeparator = (Separator)editor.FindName("NodeActionsSeparator");
                            Assert.AreEqual(Visibility.Collapsed, nodeActionsSeparator.Visibility);
                            WrapPanel row = (WrapPanel)rejoin.Parent;
                            Point rejoinOrigin = rejoin.TranslatePoint(new Point(), row);
                            Point cancelOrigin = cancel.TranslatePoint(new Point(), row);
                            Assert.IsGreaterThan(originalHeight, rejoin.ActualHeight, "The long translated label must wrap inside its button.");
                            Assert.IsLessThanOrEqualTo(row.ActualWidth + 0.5, rejoinOrigin.X + rejoin.ActualWidth);
                            Assert.IsGreaterThan(rejoinOrigin.Y, cancelOrigin.Y, "Cancel must wrap to the next line rather than clip.");

                            snapshot.SetValue(bridge, TrainPathSnapshot.Empty with
                            {
                                SelectedPathId = "path",
                                Nodes = Enumerable.Range(0, 8).Select(index => new TrainPathNodeRow(index, PathNodeType.Via,
                                    true, 1, -1, -1, index == 0 ? 31725 : null, null)).ToImmutableArray(),
                                SelectedNodeIndex = 0,
                                CanSetSelectedWaitPoint = true,
                                CanClearSelectedWaitPoint = true,
                            });
                            model.Start();
                            PumpMenuBindings();
                            ToolBar toolbar = (ToolBar)editor.FindName("EditorActionToolbar");
                            Button start = (Button)editor.FindName("SetStartButton");
                            Button end = (Button)editor.FindName("SetEndButton");
                            Button continuePath = (Button)editor.FindName("ContinuePathButton");
                            MenuItem nodeActions = (MenuItem)editor.FindName("NodeActionsMenuItem");
                            Assert.AreSame(model.SetStartHereCommand, start.Command);
                            Assert.AreSame(model.SetEndHereCommand, end.Command);
                            Assert.AreSame(model.ContinuePathCommand, continuePath.Command);
                            Assert.IsTrue(toolbar.HasOverflowItems);
                            Assert.IsTrue(nodeActions.IsVisible);
                            Assert.IsFalse(ToolBar.GetIsOverflowItem((Menu)nodeActions.Parent));
                            Assert.IsTrue(nodeActionsSeparator.IsVisible);
                            Assert.IsFalse(ToolBar.GetIsOverflowItem(nodeActionsSeparator));
                            Assert.IsGreaterThan(0, nodeActionsSeparator.ActualWidth);
                            Assert.IsGreaterThanOrEqualTo(
                                nodeActionsSeparator.TranslatePoint(new Point(nodeActionsSeparator.ActualWidth, 0), toolbar).X,
                                nodeActions.TranslatePoint(new Point(), toolbar).X + 0.5);
                            Button[] overflow = new[] { start, end, continuePath }.Where(ToolBar.GetIsOverflowItem).ToArray();
                            Assert.IsNotEmpty(overflow);
                            toolbar.IsOverflowOpen = true;
                            PumpMenuBindings();
                            Assert.IsTrue(toolbar.IsOverflowOpen);
                            Assert.IsTrue(overflow.All(button => button.IsVisible));
                            toolbar.IsOverflowOpen = false;

                            window.Width = 700;
                            PumpMenuBindings();
                            Assert.IsFalse(toolbar.HasOverflowItems);
                            Assert.IsTrue(start.IsVisible && end.IsVisible && continuePath.IsVisible && nodeActions.IsVisible);
                            window.Width = 220;
                            window.Height = 390;
                            PumpMenuBindings();

                            Expander nodeDetails = (Expander)editor.FindName("NodeDetailsExpander");
                            GridSplitter splitter = (GridSplitter)editor.FindName("NodeDetailsSplitter");
                            ListView nodes = (ListView)editor.FindName("PathNodesList");
                            Assert.IsTrue(nodeDetails.IsVisible);
                            Assert.IsTrue(nodeDetails.IsExpanded);
                            Assert.IsTrue(splitter.IsVisible);
                            double defaultListHeight = nodes.ActualHeight;
                            ListViewItem firstNode = (ListViewItem)nodes.ItemContainerGenerator.ContainerFromIndex(0);
                            ListViewItem thirdNode = (ListViewItem)nodes.ItemContainerGenerator.ContainerFromIndex(2);
                            double thirdNodeBottom = thirdNode.TranslatePoint(new Point(0, thirdNode.ActualHeight), nodes).Y;
                            Assert.IsLessThanOrEqualTo(defaultListHeight, thirdNodeBottom);
                            Assert.IsLessThan(firstNode.ActualHeight, defaultListHeight - thirdNodeBottom);
                            Assert.IsGreaterThan(defaultListHeight, nodeDetails.ActualHeight);

                            window.Height = 620;
                            PumpMenuBindings();
                            Assert.AreEqual(defaultListHeight, nodes.ActualHeight, 1);
                            window.Height = 390;
                            PumpMenuBindings();
                            splitter.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                            splitter.RaiseEvent(new DragDeltaEventArgs(0, -20) { RoutedEvent = Thumb.DragDeltaEvent });
                            splitter.RaiseEvent(new DragCompletedEventArgs(0, -20, false) { RoutedEvent = Thumb.DragCompletedEvent });
                            PumpMenuBindings();
                            Assert.AreEqual(defaultListHeight - 20, nodes.ActualHeight, 1);

                            splitter.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(splitter), Environment.TickCount, Key.Down)
                            {
                                RoutedEvent = Keyboard.KeyDownEvent,
                            });
                            PumpMenuBindings();
                            double resizedListHeight = nodes.ActualHeight;
                            Assert.AreEqual(defaultListHeight - 20 + splitter.KeyboardIncrement, resizedListHeight, 1);

                            nodeDetails.IsExpanded = false;
                            PumpMenuBindings();
                            Assert.IsFalse(splitter.IsVisible);
                            Assert.IsGreaterThan(180, nodes.ActualHeight);
                            nodeDetails.IsExpanded = true;
                            PumpMenuBindings();
                            Assert.AreEqual(resizedListHeight, nodes.ActualHeight, 1);

                            catalogScope.Catalog.Translations["American sequence"] = ["Translated American sequence"];
                            catalogScope.Catalog.Translations["No wait point"] = ["Translated no wait point"];
                            catalogScope.Catalog.Translations["Yes"] = ["Translated yes"];
                            catalogScope.Catalog.Translations["Issues ({0})"] = ["{0} — translated issues"];
                            catalogScope.Catalog.Translations["Node details"] = ["Translated node details"];
                            catalogScope.Catalog.Translations["Resize node list and details"] = ["Translated splitter label"];
                            catalogScope.Catalog.Translations["Property"] = ["Translated property heading"];
                            catalogScope.Catalog.Translations["Metadata"] = ["Translated metadata"];
                            catalogScope.Catalog.Translations["Summary"] = ["Translated summary"];
                            catalogScope.Catalog.Translations["Technical details"] = ["Translated technical details"];
                            catalogScope.Catalog.Translations["Wait until (HH:MM)"] = ["Translated time of day (HH:MM)"];
                            editor.RefreshLocalization();
                            model.RefreshLocalization();
                            PumpMenuBindings();
                            window.UpdateLayout();
                            Assert.AreEqual("Translated no wait point", model.WaitOperationOptions.Single(option => option.OperationType == WaitOperationType.None).DisplayName);
                            Assert.AreEqual("Translated American sequence", ((ComboBoxItem)editor.FindName("HornAmericanSequence")).Content);
                            Assert.AreEqual("Translated yes", ((ComboBoxItem)editor.FindName("KeepRearYes")).Content);
                            Assert.AreEqual("0 — translated issues", ((TabItem)editor.FindName("IssuesTab")).Header);
                            Assert.AreEqual("Translated node details", nodeDetails.Header);
                            Assert.AreEqual("Translated splitter label", AutomationProperties.GetName(splitter));
                            Assert.AreEqual("Translated splitter label", splitter.ToolTip);
                            ScrollViewer nodeInspector = (ScrollViewer)editor.FindName("NodeInspectorScroll");
                            GridViewColumnHeader nodePropertyHeader = (GridViewColumnHeader)editor.FindName("NodePropertyHeader");
                            GridViewColumnHeader nodeValueHeader = (GridViewColumnHeader)editor.FindName("NodeValueHeader");
                            ComboBox operation = (ComboBox)editor.FindName("WaitOperationSelector");
                            HeaderedContentControl waitUntil = (HeaderedContentControl)editor.FindName("WaitUntilRow");
                            Assert.AreEqual("Translated property heading", nodePropertyHeader.Content);
                            Assert.AreEqual("Translated time of day (HH:MM)", waitUntil.Header);
                            Expander technical = (Expander)editor.FindName("TechnicalNodeDetailsExpander");
                            Assert.AreEqual("Translated technical details", technical.Header);
                            Assert.IsTrue(((ItemsControl)technical.Content).IsVisible);
                            double valueColumn = nodeValueHeader.TranslatePoint(new Point(), nodeInspector).X;
                            Assert.IsGreaterThanOrEqualTo(valueColumn, operation.TranslatePoint(new Point(), nodeInspector).X);
                            Assert.IsLessThanOrEqualTo(nodeInspector.ViewportWidth + 1,
                                operation.TranslatePoint(new Point(operation.ActualWidth, 0), nodeInspector).X);

                            model.SelectedTabIndex = TrainPathToolWindowViewModel.PathsTabIndex;
                            PumpMenuBindings();
                            ScrollViewer pathInspector = (ScrollViewer)editor.FindName("PathInspectorScroll");
                            GridViewColumnHeader pathValueHeader = (GridViewColumnHeader)editor.FindName("PathValueHeader");
                            TextBox pathName = (TextBox)editor.FindName("PathNameEditor");
                            Expander metadata = (Expander)editor.FindName("PathMetadataExpander");
                            Expander summary = (Expander)editor.FindName("PathSummaryExpander");
                            ItemsControl summaryRows = (ItemsControl)summary.Content;
                            Assert.AreEqual("Translated property heading", ((GridViewColumnHeader)editor.FindName("PathPropertyHeader")).Content);
                            Assert.AreEqual("Translated metadata", metadata.Header);
                            Assert.AreEqual("Translated summary", summary.Header);
                            Assert.AreEqual(SystemColors.WindowColor, ((System.Windows.Media.SolidColorBrush)((StackPanel)metadata.Content).Background).Color);
                            Assert.AreEqual(SystemColors.WindowColor, ((System.Windows.Media.SolidColorBrush)summaryRows.Background).Color);
                            Assert.IsTrue(pathName.IsVisible);
                            Assert.IsTrue(summaryRows.IsVisible);
                            Assert.AreEqual(valueColumn, pathValueHeader.TranslatePoint(new Point(), pathInspector).X, 1);
                            Assert.IsLessThanOrEqualTo(pathInspector.ViewportWidth + 1,
                                pathName.TranslatePoint(new Point(pathName.ActualWidth, 0), pathInspector).X);

                            ToggleButton metadataHeader = (ToggleButton)metadata.Template.FindName("HeaderSite", metadata);
                            System.Windows.Shapes.Path chevron = (System.Windows.Shapes.Path)metadataHeader.Template.FindName("DisclosureGlyph", metadataHeader);
                            Assert.AreEqual(metadata.ActualWidth, metadataHeader.ActualWidth, 0.1);
                            Assert.AreEqual(6d, chevron.ActualWidth, 1 / System.Windows.Media.VisualTreeHelper.GetDpi(chevron).DpiScaleX);
                            Assert.IsTrue(metadataHeader.Focusable);
                            IToggleProvider toggle = (IToggleProvider)UIElementAutomationPeer.CreatePeerForElement(metadataHeader).GetPattern(PatternInterface.Toggle);
                            System.Windows.Media.Geometry expandedChevron = chevron.Data;
                            toggle.Toggle();
                            PumpMenuBindings();
                            Assert.IsFalse(metadata.IsExpanded);
                            Assert.AreNotSame(expandedChevron, chevron.Data);
                            Assert.IsFalse(pathName.IsVisible);
                            Assert.IsTrue(summaryRows.IsVisible);

                            toggle.Toggle();
                            summary.IsExpanded = false;
                            PumpMenuBindings();
                            Assert.IsTrue(pathName.IsVisible);
                            Assert.IsFalse(summaryRows.IsVisible);
                        }
                        finally
                        {
                            window.Close();
                        }
                    }
                }
            }
        }

        [STATestMethod]
        [DoNotParallelize]
        [Timeout(10000, CooperativeCancellation = true)]
        public void WhenDockTitlesAreRefreshedThenRestoredHiddenAndMapTitlesFollowTheCatalog()
        {
            using (LocalizationCatalogScope catalogScope = new LocalizationCatalogScope())
            {
                (MainWindow shell, _, LayoutAnchorable chart, LayoutAnchorablePane pane) = CreateChartShell();
                try
                {
                    DockingManager manager = DetachedTestManager(shell);
                    LayoutAnchorable routeTemplate = pane.Children.Single(item => item.ContentId == "RouteToolWindow");
                    pane.Children.Remove(routeTemplate);
                    LayoutAnchorable restoredRoute = new LayoutAnchorable { ContentId = "RouteToolWindow", Title = "Old persisted title" };
                    pane.Children.Add(restoredRoute);
                    LayoutDocumentPane documents = new LayoutDocumentPane();
                    manager.Layout.RootPanel.Children.Add(documents);
                    LayoutDocument map = new LayoutDocument { ContentId = "MapViewDocument", Title = "Old map title" };
                    documents.Children.Add(map);
                    (string ContentId, string Source)[] titles =
                    [
                        ("RouteToolWindow", "Routes"),
                        ("DebugToolWindow", "Debug Information"), ("LogToolWindow", "Logging"),
                        ("RouteNavigationToolWindow", "Route Navigation"), ("HelpToolWindow", "Help"),
                        ("MapInspectorToolWindow", "Map Inspector"),
                        ("SettingsToolWindow", "Settings"), ("TrainPathToolWindow", "Path Editor"),
                        ("PathChartToolWindow", "Path Chart"),
                    ];
                    foreach ((_, string source) in titles)
                        catalogScope.Catalog.Translations[source] = ["Translated " + source];
                    catalogScope.Catalog.Translations["Map View"] = ["Translated map"];
                    MethodInfo refresh = typeof(MainWindow).GetMethod("RefreshDockingTitles", BindingFlags.Instance | BindingFlags.NonPublic);
                    refresh.Invoke(shell, [catalogScope.Catalog]);
                    foreach ((string contentId, string source) in titles)
                    {
                        LayoutAnchorable current = manager.Layout.Descendents().OfType<LayoutAnchorable>().Single(item => item.ContentId == contentId);
                        Assert.AreEqual("Translated " + source, current.Title, contentId);
                    }
                    Assert.AreEqual("Translated Routes", routeTemplate.Title);
                    Assert.AreEqual("Translated map", map.Title);
                    Assert.IsFalse(chart.IsVisible, "Refreshing hidden titles must not show panes.");
                    Assert.AreSame(pane, restoredRoute.Parent);

                    catalogScope.Catalog.Translations.Clear();
                    refresh.Invoke(shell, [catalogScope.Catalog]);
                    foreach ((string contentId, string source) in titles)
                        Assert.AreEqual(source, manager.Layout.Descendents().OfType<LayoutAnchorable>().Single(item => item.ContentId == contentId).Title);
                    Assert.AreEqual("Routes", routeTemplate.Title);
                    Assert.AreEqual("Map View", map.Title);
                    restoredRoute.Title = "Old persisted title";
                    MethodInfo find = typeof(MainWindow).GetMethod("FindToolWindowDescriptor", BindingFlags.Instance | BindingFlags.NonPublic);
                    object descriptor = find.Invoke(shell, ["RouteToolWindow"]);
                    typeof(MainWindow).GetMethod("EnsureToolWindowAnchorable", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(shell, [descriptor]);
                    Assert.AreEqual("Routes", restoredRoute.Title, "Restored panes must not retain a persisted translated title.");
                }
                finally
                {
                    ShutdownChartShell(shell);
                }
            }
        }

        [STATestMethod]
        [DoNotParallelize]
        [Timeout(10000, CooperativeCancellation = true)]
        [DataRow(false)]
        [DataRow(true)]
        public void WhenCleanToolboxClosesThenWindowAndExitCommandCompleteWithoutConfirmation(bool useExitCommand)
        {
            using (MainWindow shell = new MainWindow())
            {
                SetField(shell, "shellInitializationTask", Task.CompletedTask);
                shell.ShowInTaskbar = false;
                shell.Show();
                bool closed = false;
                shell.Closed += (_, _) => closed = true;
                if (useExitCommand)
                    ((MainWindowViewModel)shell.DataContext).ExitCommand.Execute(null);
                else
                    shell.Close();

                PumpMenuUntil(() => closed);
            }
        }

        [STATestMethod]
        [DoNotParallelize]
        [DataRow(false)]
        [DataRow(true)]
        public void WhenUnsavedExitDialogIsShownThenLocalizedButtonsConfirmOrCancel(bool confirm)
        {
            using (LocalizationCatalogScope catalogScope = new LocalizationCatalogScope())
            {
                catalogScope.Catalog.Translations["There are unsaved path changes. If you exit now, those changes will be lost."] = ["Unsaved edits will be lost."];
                catalogScope.Catalog.Translations["Exit"] = ["Leave"];
                catalogScope.Catalog.Translations["Confirm Close"] = ["Confirm leaving"];
                catalogScope.Catalog.Translations["Cancel"] = ["Stay"];
                QuitDialog dialog = new QuitDialog();
                Grid content = (Grid)dialog.Content;
                Assert.AreEqual("Unsaved edits will be lost.", content.Children.OfType<TextBlock>().Single().Text);
                Assert.AreEqual("Leave", dialog.Title);
                Button[] buttons = content.Children.OfType<StackPanel>().Single().Children.OfType<Button>().ToArray();
                Assert.AreSequenceEqual(expectedArrayConfirmStay, buttons.Select(button => button.Content));
                Assert.AreSame(buttons[1], buttons.Single(button => button.IsDefault && button.IsCancel));
                dialog.Loaded += (_, _) => buttons[confirm ? 0 : 1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.AreEqual(confirm, dialog.ShowDialog());
            }
        }

        private static readonly string[] expectedArrayConfirmStay = new[] { "Confirm leaving", "Stay" };

        private sealed class LocalizationCatalogScope : IDisposable
        {
            private readonly CatalogDomainPattern previousPatternType;
            private readonly string previousPattern;
            private readonly string previousFolder;
            private readonly ICatalog previousMarkupCatalog;

            public LocalizationCatalogScope()
            {
                previousPatternType = (CatalogDomainPattern)typeof(CatalogManager).GetField("catalogDomainPattern", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                previousPattern = (string)typeof(CatalogManager).GetField("pattern", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                previousFolder = (string)typeof(CatalogManager).GetField("folder", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
                previousMarkupCatalog = GettextExtension.DefaultCatalog;
                CatalogManager.SetCatalogDomainPattern(CatalogDomainPattern.Static, "ToolboxLocalizationRegression");
                Catalog = CatalogManager.Catalog;
                GettextExtension.DefaultCatalog = Catalog;
            }

            public Catalog Catalog { get; }

            public void Dispose()
            {
                GettextExtension.DefaultCatalog = previousMarkupCatalog;
                CatalogManager.SetCatalogDomainPattern(previousPatternType, previousPattern, previousFolder);
            }
        }
    }
}
