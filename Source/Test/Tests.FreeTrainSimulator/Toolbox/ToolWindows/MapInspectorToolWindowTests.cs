using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.ToolWindows;
using FreeTrainSimulator.Toolbox.ViewModels;
using FreeTrainSimulator.Toolbox.Views;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Toolbox.ToolWindows
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public sealed class MapInspectorToolWindowTests
    {
        [STATestMethod]
        public void WhenHoverChangesThenOnlyTheChangedGroupIsRebuiltAndRouteSwitchClearsBoth()
        {
            TestHoverContext hover = new TestHoverContext();
            hover.Track.DetailInfo["Node Index"] = "4";
            hover.Item.DetailInfo["Item Type"] = "Signal";
            hover.Item.DetailInfo["Item Index"] = "8";
            MapInspectorToolWindow inspector = new MapInspectorToolWindow(action => action());
            inspector.UpdateContexts(hover, hover);
            inspector.RefreshSnapshot();
            Assert.AreSame(MapInspectorSnapshot.Empty, inspector.CaptureSnapshot(), "A hidden inspector should not capture provider rows.");

            using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
            {
                using (MapInspectorToolWindowViewModel viewModel = new MapInspectorToolWindowViewModel(inspector, scheduler))
                {
                    viewModel.Start();
                    inspector.RefreshSnapshot();
                    MapInspectorSnapshot first = inspector.CaptureSnapshot();
                    viewModel.Start();
                    DebugToolWindowRowViewModel trackRow = viewModel.TrackRows[0];
                    Assert.AreEqual("4", trackRow.Value);
                    Assert.AreEqual("Signal", viewModel.ItemRows[0].Value);
                    inspector.RefreshSnapshot();
                    Assert.AreSame(first, inspector.CaptureSnapshot());

                    hover.Item.DetailInfo["Item Index"] = "9";
                    hover.Item.FormattingOptions["Item Index"] = FormatOption.Bold;
                    inspector.RefreshSnapshot();
                    MapInspectorSnapshot changed = inspector.CaptureSnapshot();
                    viewModel.Start();
                    Assert.AreSame(first.Track, changed.Track);
                    Assert.AreSame(trackRow, viewModel.TrackRows[0]);
                    Assert.AreEqual("8", first.Item.Rows[1].Value, "Previously published rows are immutable.");
                    Assert.AreEqual("9", viewModel.ItemRows[1].Value);
                    Assert.IsTrue(viewModel.ItemRows[1].Bold);

                    inspector.UpdateContexts(new TestHoverContext(), null);
                    Assert.AreSame(MapInspectorSnapshot.Empty, inspector.CaptureSnapshot(), "The old route must not be visible until the next draw.");
                    viewModel.Start();
                    Assert.IsEmpty(viewModel.TrackRows);
                    Assert.IsEmpty(viewModel.ItemRows);
                }
            }
        }

        [STATestMethod]
        public void FreezeHoldsBothGroupsUntilToggleOrMenuResume()
        {
            Queue<Action> commands = new Queue<Action>();
            MapInspectorToolWindow inspector = new MapInspectorToolWindow(commands.Enqueue);
            TestHoverContext hover = new TestHoverContext();
            inspector.UpdateContexts(hover, hover);
            inspector.ToggleFreeze();
            Assert.AreSame(MapInspectorSnapshot.Empty, inspector.CaptureSnapshot(), "An empty hover cannot be frozen.");

            hover.Track.DetailInfo["Node Index"] = "4";
            hover.Item.DetailInfo["Item Index"] = "8";
            inspector.ToggleFreeze(); // Capture the current hover even before the inspector is shown.
            using (ToolWindowRefreshScheduler scheduler = new ToolWindowRefreshScheduler(Dispatcher.CurrentDispatcher))
            {
                using (MapInspectorToolWindowViewModel model = new MapInspectorToolWindowViewModel(inspector, scheduler))
                {
                    MapInspectorToolView view = new MapInspectorToolView { DataContext = model };
                    TextBlock label = (TextBlock)view.FindName("FrozenLabel");
                    TextBlock hint = (TextBlock)view.FindName("FreezeHintLabel");
                    model.Start();
                    Assert.IsTrue(model.IsFrozen);
                    view.Measure(new Size(420, 360));
                    view.Arrange(new Rect(0, 0, 420, 360));
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    Assert.AreEqual(Visibility.Visible, label.Visibility);
                    Assert.AreEqual(Visibility.Collapsed, hint.Visibility);
                    Assert.AreEqual(Colors.DarkRed, ((SolidColorBrush)label.Foreground).Color);

                    hover.Track.DetailInfo["Node Index"] = "5";
                    hover.Item.DetailInfo["Item Index"] = "9";
                    inspector.RefreshSnapshot();
                    model.Start();
                    Assert.AreEqual(("4", "8"), (model.TrackRows[0].Value, model.ItemRows[0].Value));

                    model.Stop();
                    Assert.IsTrue(model.ResumeLiveInspectionCommand.CanExecute(null));
                    model.ResumeLiveInspectionCommand.Execute(null);
                    commands.Dequeue()();
                    model.Start();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    Assert.AreEqual(Visibility.Collapsed, label.Visibility);
                    Assert.AreEqual(Visibility.Visible, hint.Visibility);
                    Assert.AreEqual(("5", "9"), (model.TrackRows[0].Value, model.ItemRows[0].Value));
                    Assert.IsFalse(model.ResumeLiveInspectionCommand.CanExecute(null));

                    inspector.ToggleFreeze();
                    hover.Track.DetailInfo["Node Index"] = "6";
                    inspector.ToggleFreeze();
                    model.Start();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                    Assert.AreEqual(Visibility.Collapsed, label.Visibility);
                    Assert.AreEqual("6", model.TrackRows[0].Value);
                }
            }
        }

        [TestMethod]
        public void RouteChangeClearsFreezeAndQueuedResumeDoesNotAffectTheNextRoute()
        {
            Queue<Action> commands = new Queue<Action>();
            MapInspectorToolWindow inspector = new MapInspectorToolWindow(commands.Enqueue);
            TestHoverContext first = new TestHoverContext();
            first.Track.DetailInfo["Node Index"] = "4";
            inspector.UpdateContexts(first, first);
            inspector.ToggleFreeze();
            inspector.RequestResumeLiveInspection();

            TestHoverContext second = new TestHoverContext();
            second.Item.DetailInfo["Item Index"] = "7";
            inspector.UpdateContexts(second, second);
            Assert.AreSame(MapInspectorSnapshot.Empty, inspector.CaptureSnapshot());
            inspector.ToggleFreeze();
            commands.Dequeue()();
            MapInspectorSnapshot frozen = inspector.CaptureSnapshot();
            Assert.IsTrue(frozen.IsFrozen);
            Assert.IsEmpty(frozen.Track.Rows);
            Assert.AreEqual("7", frozen.Item.Rows[0].Value);
        }

        private sealed class TestHoverContext : ITrackNodeInfoContext, ITrackItemInfoContext
        {
            public TestInformationProvider Track { get; } = new TestInformationProvider();
            public TestInformationProvider Item { get; } = new TestInformationProvider();
            public INameValueInformationProvider TrackNodeInfo => Track;
            public INameValueInformationProvider TrackItemInfo => Item;
            public IMapViewport Viewport => null;
            public IMapHostControl HostControl => null;
            public ToolboxContent Content => null;
            public TrackWorld TrackWorld => null;
        }

        private sealed class TestInformationProvider : INameValueInformationProvider
        {
            public InformationDictionary DetailInfo { get; } = new InformationDictionary();
            public Dictionary<string, FormatOption> FormattingOptions { get; } = new Dictionary<string, FormatOption>();
        }
    }
}