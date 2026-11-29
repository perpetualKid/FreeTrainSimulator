using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

using FreeTrainSimulator.Common;
using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Models.Track;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;
using FreeTrainSimulator.Toolbox.Views;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Tests.FreeTrainSimulator.Graphics.MapView;

using ModelItem = FreeTrainSimulator.Models.Track.TrackItemBase;
using Vector3 = Microsoft.Xna.Framework.Vector3;

namespace Tests.FreeTrainSimulator.Toolbox.ToolWindows
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class RouteNavigationToolWindowTests
    {
        [TestMethod]
        public void WhenTrackItemSearchTextIsNotNumericThenGameThreadInvokerIsNotCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => invocations++);

            routeNavigationToolWindow.SearchTrackItemByIndex("abc", false, null);

            Assert.AreEqual(0, invocations);
        }

        [STATestMethod(UseSTASynchronizationContext = true)]
        public async Task StationResultSurvivesMapHoverAndIsHiddenOnAnEmptyTab()
        {
            Tile tile = new Tile(1, 0);
            WorldLocation platformStart = new WorldLocation(tile, new Vector3(100, 0, 120));
            WorldLocation platformEnd = new WorldLocation(tile, new Vector3(100, 0, 150));
            using (ToolboxInspectionFixture fixture = await ToolboxInspectionFixture.CreateAsync(
                ImmutableArray.Create<ModelItem>(
                    new PlatformTrackItem(platformStart) { TrackItemIndex = 0, NodeIndex = 1, LinkedPlatformItem = 1, StationName = "Test Station", PlatformName = "Platform 1" },
                    new PlatformTrackItem(platformEnd) { TrackItemIndex = 1, NodeIndex = 1, LinkedPlatformItem = 0, StationName = "Test Station", PlatformName = "Platform 1" }),
                ImmutableArray<ModelItem>.Empty).ConfigureAwait(false))
            {
                using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
                {
                    RouteNavigationToolWindow tool = new RouteNavigationToolWindow(action => action());
                    tool.UpdateContext(new TestTrackNodeInfoContext { Content = fixture.Content });
                    fixture.Content.UpdateItemVisiblity(MapContentType.Tracks, true);
                    fixture.Content.UpdatePointerLocation(PointD.FromWorldLocation(platformStart), new Tile(0, -1), new Tile(3, 1));
                    InformationDictionary hover = fixture.Content.TrackNodeInfo.DetailInfo;
                    Assert.AreEqual("Vector Section", hover["Node Type"]);

                    using (RouteNavigationToolWindowViewModel model = new RouteNavigationToolWindowViewModel(tool, scheduler))
                    {
                        model.Start();
                        tool.RefreshSnapshot();
                        model.Start();
                        Assert.HasCount(1, model.Stations);
                        model.UserSelectStation(model.Stations[0]);
                        Assert.AreSame(hover, fixture.Content.TrackNodeInfo.DetailInfo);

                        RouteNavigationToolView view = new RouteNavigationToolView { DataContext = model };
                        Grid layout = (Grid)view.FindName("NavigationLayout");
                        TabControl tabs = (TabControl)view.FindName("NavigationTabs");
                        DockPanel result = (DockPanel)view.FindName("SelectedResult");
                        TextBlock resultHeader = (TextBlock)view.FindName("SelectedResultHeader");
                        model.Start();
                        MeasureNavigation(view);
                        Assert.AreEqual(Visibility.Visible, result.Visibility);
                        Assert.AreEqual("Selected Station", resultHeader.Text);
                        Assert.IsGreaterThanOrEqualTo(80, layout.RowDefinitions[2].ActualHeight);
                        Assert.AreEqual(model.PropertyLabel, ((GridViewColumnHeader)view.FindName("ResultPropertyHeader")).Content);
                        Assert.AreEqual(model.ValueLabel, ((GridViewColumnHeader)view.FindName("ResultValueHeader")).Content);
                        Assert.AreEqual("Test Station", model.DetailRows.Single(row => row.Name == "Name").Value);
                        RouteNavigationSnapshot stationResult = tool.CaptureRouteNavigationSnapshot();

                        fixture.Content.UpdatePointerLocation(PointD.FromWorldLocation(platformEnd), new Tile(0, -1), new Tile(3, 1));
                        tool.RefreshSnapshot();
                        Assert.AreSame(stationResult, tool.CaptureRouteNavigationSnapshot());
                        tabs.SelectedIndex = (int)RouteNavigationToolWindow.Tab.TrackNode;
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                        MeasureNavigation(view);
                        Assert.AreEqual(Visibility.Collapsed, result.Visibility);
                        Assert.AreEqual(0d, layout.RowDefinitions[2].ActualHeight);
                        Assert.IsEmpty(model.DetailRows);

                        model.TrackNodeSearchText = "1";
                        model.TrackNodeSearchCommand.Execute(null);
                        model.Start();
                        Assert.AreEqual(Visibility.Visible, result.Visibility);
                        Assert.AreEqual("Selected Track Node", resultHeader.Text);

                        tabs.SelectedIndex = (int)RouteNavigationToolWindow.Tab.Stations;
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                        Assert.AreEqual(Visibility.Visible, result.Visibility);
                        Assert.AreEqual("Selected Station", resultHeader.Text);
                        Assert.AreEqual("Test Station", model.DetailRows.Single(row => row.Name == "Name").Value);
                    }
                }
            }
        }

        private static void MeasureNavigation(RouteNavigationToolView view)
        {
            Size size = new Size(520, 560);
            view.Measure(size);
            view.Arrange(new Rect(size));
            view.UpdateLayout();
        }

        [TestMethod]
        public void WhenTrackItemSearchTextIsNegativeThenGameThreadInvokerIsNotCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => invocations++);

            routeNavigationToolWindow.SearchTrackItemByIndex("-1", false, null);

            Assert.AreEqual(0, invocations);
        }

        [TestMethod]
        public void WhenTrackItemSearchTextIsNumericThenGameThreadInvokerIsCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(action =>
            {
                invocations++;
                action();
            });
            routeNavigationToolWindow.UpdateContext(new TestTrackNodeInfoContext());

            routeNavigationToolWindow.SearchTrackItemByIndex("12", false, null);

            Assert.AreEqual(1, invocations);
        }

        [TestMethod]
        public void WhenRoadTrackItemSearchTextIsNumericThenGameThreadInvokerIsCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(action =>
            {
                invocations++;
                action();
            });
            routeNavigationToolWindow.UpdateContext(new TestTrackNodeInfoContext());

            routeNavigationToolWindow.SearchTrackItemByIndex("3", true, null);

            Assert.AreEqual(1, invocations);
        }

        [TestMethod]
        public void WhenTrackItemSearchHasNoContentThenGameThreadInvokerIsStillCalledButNavigationIsSkipped()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(action =>
            {
                invocations++;
                action();
            });

            routeNavigationToolWindow.SearchTrackItemByIndex("0", false, null);

            Assert.AreEqual(1, invocations);
        }

        [TestMethod]
        public void WhenTrackNodeSearchTextIsNotNumericThenGameThreadInvokerIsNotCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => invocations++);

            routeNavigationToolWindow.SearchTrackNodeByIndex("abc", false, null);

            Assert.AreEqual(0, invocations);
        }

        [TestMethod]
        public void WhenTrackNodeSearchTextIsNumericThenGameThreadInvokerIsCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(action =>
            {
                invocations++;
                action();
            });
            routeNavigationToolWindow.UpdateContext(new TestTrackNodeInfoContext());

            routeNavigationToolWindow.SearchTrackNodeByIndex("5", true, null);

            Assert.AreEqual(1, invocations);
        }

        [TestMethod]
        public void WhenNavigateToStationWithNegativeIndexThenGameThreadInvokerIsNotCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => invocations++);

            routeNavigationToolWindow.NavigateToStation(-1, null);

            Assert.AreEqual(0, invocations);
        }

        [TestMethod]
        public void WhenNavigateToPlatformWithNegativeIndexThenGameThreadInvokerIsNotCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => invocations++);

            routeNavigationToolWindow.NavigateToPlatform(-1, null);

            Assert.AreEqual(0, invocations);
        }

        [TestMethod]
        public void WhenNavigateToSidingWithNegativeIndexThenGameThreadInvokerIsNotCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => invocations++);

            routeNavigationToolWindow.NavigateToSiding(-1, null);

            Assert.AreEqual(0, invocations);
        }

        [TestMethod]
        public void WhenNavigateToStationWithValidIndexThenGameThreadInvokerIsCalled()
        {
            int invocations = 0;
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(action =>
            {
                invocations++;
                action();
            });
            routeNavigationToolWindow.UpdateContext(new TestTrackNodeInfoContext());

            routeNavigationToolWindow.NavigateToStation(0, null);

            Assert.AreEqual(1, invocations);
        }

        [TestMethod]
        public void WhenInactiveRefreshSnapshotThenSnapshotRemainsEmpty()
        {
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => { })
            {
                Active = false,
            };
            routeNavigationToolWindow.UpdateContext(new TestTrackNodeInfoContext());

            routeNavigationToolWindow.RefreshSnapshot();

            Assert.AreSame(RouteNavigationSnapshot.Empty, routeNavigationToolWindow.CaptureRouteNavigationSnapshot());
        }

        [TestMethod]
        public void WhenSnapshotIsEmptyThenDetailRowsAreEmpty()
        {
            RouteNavigationToolWindow routeNavigationToolWindow = new RouteNavigationToolWindow(_ => { })
            {
                Active = false,
            };

            Assert.IsEmpty(routeNavigationToolWindow.CaptureRouteNavigationSnapshot().Results);
        }

        [TestMethod]
        public async Task SuccessfulLookupsPublishOnlyToTheirOwnTab()
        {
            using (ToolboxInspectionFixture fixture = await ToolboxInspectionFixture.CreateDefaultAsync().ConfigureAwait(false))
            {
                RouteNavigationToolWindow tool = new RouteNavigationToolWindow(action => action()) { Active = true };
                tool.UpdateContext(new TestTrackNodeInfoContext { Content = fixture.Content });
                RouteNavigationToken route = tool.CaptureRouteNavigationSnapshot().RouteIdentity;

                tool.SearchTrackItemByIndex("0", true, route);
                RouteNavigationSnapshot itemResult = tool.CaptureRouteNavigationSnapshot();
                Assert.HasCount(1, itemResult.Results);
                Assert.IsTrue(itemResult.Results.ContainsKey(RouteNavigationToolWindow.Tab.TrackItem));

                tool.SearchTrackNodeByIndex("1", false, route);
                RouteNavigationSnapshot nodeResult = tool.CaptureRouteNavigationSnapshot();
                Assert.HasCount(2, nodeResult.Results);
                Assert.AreEqual(itemResult.Results[RouteNavigationToolWindow.Tab.TrackItem], nodeResult.Results[RouteNavigationToolWindow.Tab.TrackItem]);
                Assert.IsTrue(nodeResult.Results.ContainsKey(RouteNavigationToolWindow.Tab.TrackNode));

                tool.SearchTrackNodeByIndex("99", true, route);
                Assert.AreSame(nodeResult, tool.CaptureRouteNavigationSnapshot());
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public async Task RouteReplacementClearsResultsAndRejectsQueuedLookupsEvenWhileInactive(bool unloadBeforeReload)
        {
            using (ToolboxInspectionFixture first = await ToolboxInspectionFixture.CreateDefaultAsync().ConfigureAwait(false))
            {
                using (ToolboxInspectionFixture second = await ToolboxInspectionFixture.CreateDefaultAsync().ConfigureAwait(false))
                {
                    Queue<Action> commands = new Queue<Action>();
                    RouteNavigationToolWindow tool = new RouteNavigationToolWindow(commands.Enqueue);
                    tool.UpdateContext(new TestTrackNodeInfoContext { Content = first.Content });
                    RouteNavigationToken firstRoute = tool.CaptureRouteNavigationSnapshot().RouteIdentity;
                    Assert.IsNotNull(firstRoute);
                    tool.UpdateContext(new TestTrackNodeInfoContext { Content = first.Content });
                    Assert.AreSame(firstRoute, tool.CaptureRouteNavigationSnapshot().RouteIdentity);

                    tool.SearchTrackNodeByIndex("1", false, firstRoute);
                    commands.Dequeue()();
                    Assert.HasCount(1, tool.CaptureRouteNavigationSnapshot().Results);
                    tool.SearchTrackItemByIndex("0", true, firstRoute);

                    if (unloadBeforeReload)
                    {
                        tool.UpdateContext(null);
                        Assert.IsNull(tool.CaptureRouteNavigationSnapshot().RouteIdentity);
                    }

                    ToolboxInspectionFixture current = unloadBeforeReload ? first : second;
                    int fitCount = current.Camera.FitCount;
                    tool.UpdateContext(new TestTrackNodeInfoContext { Content = current.Content });
                    RouteNavigationSnapshot replacement = tool.CaptureRouteNavigationSnapshot();
                    Assert.IsNotNull(replacement.RouteIdentity);
                    Assert.AreNotSame(firstRoute, replacement.RouteIdentity);
                    Assert.IsEmpty(replacement.Results);
                    commands.Dequeue()();
                    Assert.AreSame(replacement, tool.CaptureRouteNavigationSnapshot());
                    Assert.AreEqual(fitCount, current.Camera.FitCount);

                    tool.UpdateContext(null);
                    Assert.AreSame(RouteNavigationSnapshot.Empty, tool.CaptureRouteNavigationSnapshot());
                }
            }
        }

        private sealed class TestTrackNodeInfoContext : ITrackNodeInfoContext
        {
            public INameValueInformationProvider TrackNodeInfo => null;

            public IMapViewport Viewport => null;

            public IMapHostControl HostControl => null;

            public ToolboxContent Content { get; init; }

            public TrackWorld TrackWorld => null;
        }
    }
}
