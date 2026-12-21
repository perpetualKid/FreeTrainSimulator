using System;
using System.Globalization;
using System.Linq;
using System.Threading;

using AvalonDock.Layout;

using GetText;
using GetText.Wpf;
using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Toolbox
{
    // The shell initializes localization before map startup. Later game-thread language changes are
    // forwarded through the host to re-localize the persistent shell against the shared catalog.
    //
    // Unlike fresh modal dialogs (which can use the {gt:Gettext} markup extension), the long-lived MainWindow
    // must support runtime language switching. WPF markup extensions resolve only once at parse time, so the
    // shell relies on Localizer.Revert/Localize: it restores the original (source) strings, then re-translates
    // every non-bound Text/Title/Content/Header/ToolTip in the visual/logical tree. Data-bound properties
    // (e.g. the dynamic status-bar fields) are intentionally skipped by the localizer and stay dynamic.
    public partial class MainWindow
    {
        [LoggerMessage(EventId = 20, Level = LogLevel.Trace, SkipEnabledCheck = true, Message = "{Reason}")]
        private static partial void LogUnsupportedWpfCulture(ILogger logger, string reason);

        // Remembers the original (pre-translation) string values so a later language switch can revert before
        // re-localizing. This is the GetText.Wpf store for the WPF shell tree; the hosted MonoGame host form
        // has no localizable WinForms controls, so it needs no separate WinForms localization store.
        private readonly ObjectPropertiesStore wpfLocalizationStore = new ObjectPropertiesStore();

        private void MapHost_LanguageChanged(object sender, EventArgs e)
        {
            ApplyWpfLanguage(MapHost.CurrentLanguage);
        }

        // Sets the UI thread's culture to match the hosted game's active language, refreshes the shared
        // catalog, points the XAML markup extension/converter at it, and re-localizes the shell tree. Safe to
        // call repeatedly; the first call simply stores originals and translates, later calls revert first.
        private void ApplyWpfLanguage(string language)
        {
            CultureInfo culture = ResolveCulture(language);
            Thread.CurrentThread.CurrentCulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;

            // Restore the source strings captured on the previous pass before switching catalogs, so we never
            // translate an already-translated value.
            Localizer.Revert(this, wpfLocalizationStore);
            CatalogManager.Reset();

            Catalog catalog = CatalogManager.Catalog;

            // Drives the {gt:Gettext} markup extension and CatalogConverter used by the modal dialogs.
            GettextExtension.DefaultCatalog = catalog;

            Localizer.Localize(this, catalog, wpfLocalizationStore);
            MapInspectorMenuItem?.Header = catalog.GetString("Map Inspector");
            ResumeLiveInspectionMenuItem?.Header = catalog.GetString("Resume Live Inspection");
            RefreshDockingTitles(catalog);
            viewModel.Menu?.RefreshLocalization();
            viewModel.RouteNavigationTool?.RefreshLocalization();
            viewModel.SettingsTool?.RefreshLocalization();
            viewModel.TrainPathTool?.RefreshLocalization();
            viewModel.PathChartTool?.RefreshLocalization();
            if (TrainPathToolAnchorable?.Content is Views.TrainPathToolView pathView)
                pathView.RefreshLocalization();
            if (PathChartToolAnchorable.Content is Views.PathChartToolView chartView)
                chartView.RefreshLocalization();
            if (MapInspectorToolAnchorable?.Content is Views.MapInspectorToolView inspectorView)
                inspectorView.RefreshLocalization();
        }

        private void RefreshDockingTitles(Catalog catalog)
        {
            // AvalonDock headers bind to layout models outside the WPF localization tree.
            foreach (ToolWindowDescriptor descriptor in toolWindowDescriptors)
            {
                string title = catalog.GetString(descriptor.Title);
                LayoutAnchorable template = descriptor.TemplateAnchorable();
                template?.Title = title;
                LayoutAnchorable current = FindToolWindowAnchorable(descriptor.ContentId);
                if (current != null && !ReferenceEquals(current, template))
                    current.Title = title;
            }
            LayoutDocument mapDocument = DockingManager.Layout?.Descendents().OfType<LayoutDocument>()
                .FirstOrDefault(document => string.Equals(document.ContentId, "MapViewDocument", StringComparison.Ordinal));
            mapDocument?.Title = catalog.GetString("Map View");
        }

        private static CultureInfo ResolveCulture(string language)
        {
            if (string.IsNullOrEmpty(language))
                return CultureInfo.InstalledUICulture;

            try
            {
                return new CultureInfo(language);
            }
            catch (CultureNotFoundException exception)
            {
                ILogger logger = Logger;
                if (logger.IsEnabled(LogLevel.Trace))
                    LogUnsupportedWpfCulture(logger, exception.Message);
                return CultureInfo.InstalledUICulture;
            }
        }
    }
}
