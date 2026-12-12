using System.Collections.Generic;
using System.Linq;

using FreeTrainSimulator.Common.DebugInfo;
using FreeTrainSimulator.Common.Position;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Runtime.Track;
using FreeTrainSimulator.Toolbox.ToolWindows;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Toolbox.ToolWindows
{
    [TestClass]
    [OSCondition(OperatingSystems.Windows)]
    public class StatusBarToolWindowTests
    {
        private static readonly string[] expectedTrackNodeTrackItems = new[] { "TrackNode", "TrackItem" };
        private static readonly string[] expectedArray = new[] { "Tile", "LocalCoordinates", "GeographicCoordinates", "TrackNode", "TrackItem" };

        [TestMethod]
        public void WhenNoContextsRefreshSnapshotThenOnlyTrackAndItemPlaceholdersArePublished()
        {
            StatusBarToolWindow statusBar = new StatusBarToolWindow();

            statusBar.RefreshSnapshot();

            Assert.AreSequenceEqual(expectedTrackNodeTrackItems, statusBar.CaptureSnapshot().Fields.Select(field => field.Key).ToArray());
        }

        [TestMethod]
        public void WhenMapLocationIsAvailableThenGeographicCoordinatesFollowTileAndLocalCoordinates()
        {
            StatusBarToolWindow statusBar = new StatusBarToolWindow();
            PointD point = new PointD(-5826 * 2048d + 553.7, 14746 * 2048d - 512.5);
            WorldLocation location = PointD.ToWorldLocation(point);
            Assert.AreEqual(1, EarthCoordinates.ConvertWTC(location.Tile, location.Location, out double latitude, out double longitude));
            (string latitudeText, string longitudeText) = EarthCoordinates.ToString(latitude, longitude);

            statusBar.UpdateContexts(new TestMapLocationContext(point), null, null);
            statusBar.RefreshSnapshot();
            StatusBarSnapshot snapshot = statusBar.CaptureSnapshot();
            Assert.AreSequenceEqual(expectedArray, snapshot.Fields.Select(field => field.Key).ToArray());
            Assert.AreEqual("-5826, 14746", snapshot.Fields[0].Value);
            Assert.AreEqual($"{553.7:F1}, {-512.5:F1}", snapshot.Fields[1].Value);
            Assert.AreEqual($"{latitudeText} {longitudeText}", snapshot.Fields[2].Value);

            statusBar.UpdateContexts(null, null, null);
            statusBar.RefreshSnapshot();
            Assert.AreSequenceEqual(expectedTrackNodeTrackItems, statusBar.CaptureSnapshot().Fields.Select(field => field.Key).ToArray());
        }

        [TestMethod]
        public void WhenTrackNodeProviderHasNodeIndexThenTrackFieldUsesThatValue()
        {
            TestInformationProvider trackNodeProvider = new TestInformationProvider();
            trackNodeProvider.DetailInfo["Node Index"] = "425";
            StatusBarToolWindow statusBar = new StatusBarToolWindow();
            statusBar.UpdateContexts(null, new TestTrackNodeInfoContext(trackNodeProvider), null);

            statusBar.RefreshSnapshot();

            StatusBarField trackField = statusBar.CaptureSnapshot().Fields.Single(field => field.Key == "TrackNode");
            Assert.AreEqual("425", trackField.Value);
        }

        [TestMethod]
        public void WhenTrackItemProviderHasTypeAndIndexThenItemFieldCombinesThem()
        {
            TestInformationProvider trackItemProvider = new TestInformationProvider();
            trackItemProvider.DetailInfo["Item Type"] = "Siding";
            trackItemProvider.DetailInfo["Item Index"] = "12";
            StatusBarToolWindow statusBar = new StatusBarToolWindow();
            statusBar.UpdateContexts(null, null, new TestTrackItemInfoContext(trackItemProvider));

            statusBar.RefreshSnapshot();

            StatusBarField itemField = statusBar.CaptureSnapshot().Fields.Single(field => field.Key == "TrackItem");
            Assert.AreEqual("Siding 12", itemField.Value);
        }

        [TestMethod]
        public void WhenTrackItemProviderIsEmptyThenItemFieldValueIsNull()
        {
            StatusBarToolWindow statusBar = new StatusBarToolWindow();
            statusBar.UpdateContexts(null, null, new TestTrackItemInfoContext(null));

            statusBar.RefreshSnapshot();

            StatusBarField itemField = statusBar.CaptureSnapshot().Fields.Single(field => field.Key == "TrackItem");
            Assert.IsNull(itemField.Value);
        }

        private sealed class TestMapLocationContext : IMapLocationContext
        {
            public TestMapLocationContext(PointD worldPosition) => WorldPosition = worldPosition;

            public PointD WorldPosition { get; }
        }

        private sealed class TestTrackNodeInfoContext : ITrackNodeInfoContext
        {
            public TestTrackNodeInfoContext(INameValueInformationProvider provider)
            {
                TrackNodeInfo = provider;
            }

            public INameValueInformationProvider TrackNodeInfo { get; }

            public IMapViewport Viewport => null;

            public IMapHostControl HostControl => null;

            public ToolboxContent Content => null;

            public TrackWorld TrackWorld => null;
        }

        private sealed class TestTrackItemInfoContext : ITrackItemInfoContext
        {
            public TestTrackItemInfoContext(INameValueInformationProvider provider)
            {
                TrackItemInfo = provider;
            }

            public INameValueInformationProvider TrackItemInfo { get; }

            public IMapViewport Viewport => null;

            public TrackWorld TrackWorld => null;
        }

        private sealed class TestInformationProvider : INameValueInformationProvider
        {
            public InformationDictionary DetailInfo { get; } = new InformationDictionary();

            public Dictionary<string, FormatOption> FormattingOptions { get; } = new Dictionary<string, FormatOption>();
        }
    }
}
