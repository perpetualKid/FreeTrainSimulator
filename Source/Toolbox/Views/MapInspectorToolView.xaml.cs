using System.Windows.Controls;

using GetText;

namespace FreeTrainSimulator.Toolbox.Views
{
    internal partial class MapInspectorToolView : UserControl
    {
        public MapInspectorToolView()
        {
            InitializeComponent();
            RefreshLocalization();
        }

        internal void RefreshLocalization()
        {
            Catalog catalog = CatalogManager.Catalog;
            PropertyHeader.Content = catalog.GetString("Property");
            ValueHeader.Content = catalog.GetString("Value");
            TrackGroup.Header = catalog.GetString("Track / Road");
            ItemGroup.Header = catalog.GetString("Nearby Item");
            FreezeHintLabel.Text = catalog.GetString("On the map, press F6 to freeze details.");
            FrozenLabel.Text = catalog.GetString("Frozen");
        }
    }
}