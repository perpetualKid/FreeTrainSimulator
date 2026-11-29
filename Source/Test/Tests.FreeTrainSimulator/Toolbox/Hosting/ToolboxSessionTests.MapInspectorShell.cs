using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Xml.Linq;

using AvalonDock;
using AvalonDock.Layout;

using FreeTrainSimulator.Toolbox;
using FreeTrainSimulator.Toolbox.Views;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Tests.FreeTrainSimulator.Toolbox.Hosting
{
    public sealed partial class ToolboxSessionTests
    {
        [TestMethod]
        public void WhenShellUsesDefaultLayoutThenMapInspectorIsSelectedBesideHelpAndDebug()
        {
            using (Stream stream = typeof(ToolboxSessionTests).Assembly.GetManifestResourceStream("Tests.FreeTrainSimulator.Toolbox.MainWindow.xaml"))
            {
                XDocument xaml = XDocument.Load(stream);
                XElement inspector = xaml.Descendants().Single(element => (string)element.Attribute("ContentId") == "MapInspectorToolWindow");
                Assert.AreSequenceEqual(expectedArray0, inspector.Parent.Elements().Except([inspector]).Select(element => (string)element.Attribute("ContentId")).ToArray());
                Assert.AreEqual("True", (string)inspector.Attribute("IsSelected"));
                Assert.AreEqual("2*", (string)inspector.Parent.Attribute("DockHeight"));
            }
        }

        [STATestMethod]
        [DataRow("docked")]
        [DataRow("hidden")]
        [DataRow("both hidden")]
        [DataRow("floating")]
        public void WhenLegacyLayoutIsRestoredThenMapInspectorUsesLowerDockWithoutChangingHelp(string helpPlacement)
        {
            (MainWindow shell, _, _, LayoutAnchorablePane mainPane) = CreateChartShell();
            try
            {
                DockingManager manager = mainPane.Root.Manager;
                LayoutAnchorable inspector = mainPane.Children.Single(tool => tool.ContentId == "MapInspectorToolWindow");
                LayoutAnchorable help = mainPane.Children.Single(tool => tool.ContentId == "HelpToolWindow");
                LayoutAnchorable debug = mainPane.Children.Single(tool => tool.ContentId == "DebugToolWindow");
                LayoutAnchorablePane lowerRight = new LayoutAnchorablePane { DockHeight = new GridLength(267) };
                LayoutAnchorablePaneGroup right = new LayoutAnchorablePaneGroup(lowerRight) { Orientation = Orientation.Vertical };
                manager.Layout.RootPanel.Children.Add(right);
                lowerRight.Children.Add(help);
                lowerRight.Children.Add(debug);
                mainPane.Children.Remove(inspector);
                help.IsSelected = true;
                if (helpPlacement is "hidden" or "both hidden")
                    help.Hide();
                if (helpPlacement == "both hidden")
                    debug.Hide();
                if (helpPlacement == "floating")
                {
                    ((ILayoutPreviousContainer)help).PreviousContainer = lowerRight;
                    LayoutAnchorablePane floatingPane = new LayoutAnchorablePane();
                    LayoutAnchorableFloatingWindow floatingWindow = new LayoutAnchorableFloatingWindow
                    {
                        RootPanel = new LayoutAnchorablePaneGroup(floatingPane),
                    };
                    manager.Layout.FloatingWindows.Add(floatingWindow);
                    floatingPane.Children.Add(help);
                }

                LayoutAnchorable Find(string id) => manager.Layout.Descendents().OfType<LayoutAnchorable>().Single(tool => tool.ContentId == id);
                MethodInfo save = typeof(MainWindow).GetMethod("SerializeDockLayout", BindingFlags.Instance | BindingFlags.NonPublic);
                MethodInfo restore = typeof(MainWindow).GetMethod("DeserializeDockLayout", BindingFlags.Instance | BindingFlags.NonPublic);
                restore.Invoke(shell, [save.Invoke(shell, null)]);
                LayoutAnchorable migratedInspector = Find("MapInspectorToolWindow");
                LayoutAnchorable restoredHelp = Find("HelpToolWindow");
                LayoutAnchorable restoredDebug = Find("DebugToolWindow");
                LayoutAnchorablePane restoredDock = (LayoutAnchorablePane)migratedInspector.Parent;
                Assert.AreEqual(267, restoredDock.DockHeight.Value);
                Assert.IsTrue(migratedInspector.IsVisible);
                Assert.AreEqual(helpPlacement is "hidden" or "both hidden", restoredHelp.IsHidden);
                Assert.AreEqual(helpPlacement == "floating", restoredHelp.IsFloating);
                if (helpPlacement == "both hidden")
                {
                    Assert.AreSame(restoredDock, ((ILayoutPreviousContainer)restoredHelp).PreviousContainer);
                    Assert.IsTrue(restoredDebug.IsHidden);
                    Assert.AreSame(migratedInspector, restoredDock.SelectedContent);
                }
                else
                {
                    Assert.AreSame(restoredDebug.Parent, restoredDock);
                    Assert.AreSame(helpPlacement == "docked" ? restoredHelp : restoredDebug, restoredDock.SelectedContent);
                }

                migratedInspector.Hide();
                restore.Invoke(shell, [save.Invoke(shell, null)]);
                Assert.IsTrue(Find("MapInspectorToolWindow").IsHidden, "A saved inspector must keep its visibility preference.");
            }
            finally
            {
                ShutdownChartShell(shell);
            }
        }

        [STATestMethod]
        [DoNotParallelize]
        public void WhenMapInspectorLanguageChangesThenHeadersAreRelocalizedWithoutReopeningGroups()
        {
            using (LocalizationCatalogScope scope = new LocalizationCatalogScope())
            {
                MapInspectorToolView view = new MapInspectorToolView();
                Expander track = (Expander)view.FindName("TrackGroup");
                Expander item = (Expander)view.FindName("ItemGroup");
                track.IsExpanded = false;
                scope.Catalog.Translations["Track / Road"] = ["Translated track"];
                scope.Catalog.Translations["Nearby Item"] = ["Translated item"];
                scope.Catalog.Translations["Property"] = ["Translated property"];
                scope.Catalog.Translations["Value"] = ["Translated value"];
                scope.Catalog.Translations["Frozen"] = ["Translated frozen"];
                scope.Catalog.Translations["On the map, press F6 to freeze details."] = ["Translated F6 hint"];

                view.RefreshLocalization();

                Assert.AreEqual("Translated track", track.Header);
                Assert.AreEqual("Translated item", item.Header);
                Assert.AreEqual("Translated property", ((GridViewColumnHeader)view.FindName("PropertyHeader")).Content);
                Assert.AreEqual("Translated value", ((GridViewColumnHeader)view.FindName("ValueHeader")).Content);
                Assert.AreEqual("Translated frozen", ((TextBlock)view.FindName("FrozenLabel")).Text);
                Assert.AreEqual("Translated F6 hint", ((TextBlock)view.FindName("FreezeHintLabel")).Text);
                Assert.IsFalse(track.IsExpanded);
                Assert.IsTrue(item.IsExpanded);
            }
        }

        private static readonly string[] expectedArray0 = new[] { "HelpToolWindow", "DebugToolWindow" };
    }
}