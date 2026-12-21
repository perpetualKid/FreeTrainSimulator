using System;
using System.Collections.Immutable;

using FreeTrainSimulator.Common.Logging;
using FreeTrainSimulator.Graphics.MapView;
using FreeTrainSimulator.Toolbox.Hosting;
using FreeTrainSimulator.Toolbox.PopupWindows;
using Microsoft.Extensions.Logging;

namespace FreeTrainSimulator.Toolbox.ToolWindows
{
    /// <summary>
    /// One selectable route-navigation entry in a name list (station, platform, or siding). Carries only the
    /// index into the matching <see cref="ToolboxContent"/> list plus display/grouping text, so the WPF view
    /// model never references the internal map widget types.
    /// </summary>
    internal readonly record struct RouteNavigationRow
    {
        /// <summary>Index into the matching <see cref="ToolboxContent"/> navigation list, used to request navigation.</summary>
        public int Index { get; init; }

        /// <summary>Display name of the entity (station, platform, or siding name).</summary>
        public string Name { get; init; }

        /// <summary>Grouping label: owning station for platforms, nearest station for sidings, or null for stations.</summary>
        public string GroupName { get; init; }

        public RouteNavigationRow(int index, string name, string groupName)
        {
            Index = index;
            Name = name;
            GroupName = groupName;
        }
    }

    /// <summary>Reference identity for one load of route content, not for the route's persisted ID.</summary>
    internal sealed class RouteNavigationToken
    {
    }

    /// <summary>
    /// Immutable snapshot of the hosted route-navigation tool window state, captured on the game thread and
    /// read lock-free by the WPF view model. Holds the station, platform, and siding name lists plus the
    /// last successful result for each navigation tab. Map hover is not part of this snapshot.
    /// </summary>
    internal sealed record RouteNavigationSnapshot
    {
        /// <summary>Selectable station rows for the Stations tab.</summary>
        public ImmutableArray<RouteNavigationRow> Stations { get; init; }

        /// <summary>Selectable platform rows (grouped by station) for the Platforms tab.</summary>
        public ImmutableArray<RouteNavigationRow> Platforms { get; init; }

        /// <summary>Selectable siding rows (grouped by nearest station) for the Sidings tab.</summary>
        public ImmutableArray<RouteNavigationRow> Sidings { get; init; }

        /// <summary>Identity of the loaded route instance, or null when no route is loaded.</summary>
        public RouteNavigationToken RouteIdentity { get; init; }

        /// <summary>Details by tab, captured only after successful navigation.</summary>
        public ImmutableDictionary<RouteNavigationToolWindow.Tab, ImmutableArray<ToolWindowRow>> Results { get; init; }
            = ImmutableDictionary<RouteNavigationToolWindow.Tab, ImmutableArray<ToolWindowRow>>.Empty;

        public RouteNavigationSnapshot(ImmutableArray<RouteNavigationRow> stations,
            ImmutableArray<RouteNavigationRow> platforms, ImmutableArray<RouteNavigationRow> sidings)
        {
            Stations = stations;
            Platforms = platforms;
            Sidings = sidings;
        }

        public static RouteNavigationSnapshot Empty { get; } = new RouteNavigationSnapshot(
            ImmutableArray<RouteNavigationRow>.Empty, ImmutableArray<RouteNavigationRow>.Empty,
            ImmutableArray<RouteNavigationRow>.Empty);
    }

    /// <summary>
    /// Hosted-mode bridge exposing combined route navigation as a single dockable WPF tool window. Ports the
    /// legacy TrackViewer "jump to station/platform/siding" menu and folds in the existing by-id track item and
    /// track node lookups into one place.
    /// <para>
    /// Like the other hosted bridges it uses a pull/snapshot model: <see cref="RefreshSnapshot"/> publishes the
    /// station/platform/siding name lists from <see cref="ToolboxContent"/> on the game thread and the WPF view
    /// model reads the latest snapshot lock-free through <see cref="CaptureRouteNavigationSnapshot"/>. All
    /// navigation actions mutate game-thread state (viewport, highlight), so they are marshaled back onto the
    /// game thread through the supplied invoker (mirroring <see cref="HostedToolboxMenu"/>).
    /// </para>
    /// </summary>
    internal sealed partial class RouteNavigationToolWindow : IToolboxToolWindow
    {
        private static ILogger Logger => ApplicationSession.GetLogger(typeof(RouteNavigationToolWindow));

        [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "Cannot search for a track item: enter a non-negative integer index.")]
        private static partial void LogInvalidTrackItemIndex(ILogger logger);

        [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Cannot search for a track node: enter a non-negative integer index.")]
        private static partial void LogInvalidTrackNodeIndex(ILogger logger);

        [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Cannot navigate: the route is no longer available.")]
        private static partial void LogNavigationRouteUnavailable(ILogger logger);

        internal enum Tab
        {
            Stations,
            Platforms,
            Sidings,
            TrackItem,
            TrackNode,
        }

        private readonly Action<Action> gameThreadInvoker;
        private ToolboxContent content;
        private volatile RouteNavigationSnapshot snapshot = RouteNavigationSnapshot.Empty;
        private volatile bool active;

        private bool navigationDataCaptured;

        internal RouteNavigationToolWindow(Action<Action> gameThreadInvoker)
        {
            this.gameThreadInvoker = gameThreadInvoker ?? throw new ArgumentNullException(nameof(gameThreadInvoker));
        }

        public ToolboxWindowType WindowType => ToolboxWindowType.RouteNavigationWindow;

        public string Title => "Route Navigation";

        public bool Active
        {
            get => active;
            set => active = value;
        }

        public ToolWindowSnapshot CaptureSnapshot() => ToolWindowSnapshot.Empty;

        /// <summary>Captures the latest route-navigation snapshot. Safe to call from the WPF UI thread.</summary>
        internal RouteNavigationSnapshot CaptureRouteNavigationSnapshot() => snapshot;

        /// <summary>
        /// Updates the active track-node information context (which also exposes the route content, viewport,
        /// and track world). Called on the game thread when the content area changes (route loaded/unloaded).
        /// </summary>
        internal void UpdateContext(ITrackNodeInfoContext context)
        {
            if (ReferenceEquals(content, context?.Content))
                return;

            content = context?.Content;
            navigationDataCaptured = false;
            snapshot = content == null ? RouteNavigationSnapshot.Empty : RouteNavigationSnapshot.Empty with { RouteIdentity = new RouteNavigationToken() };
        }

        /// <summary>
        /// Rebuilds the immutable snapshot from the current route content. Must be called on the game thread; a
        /// no-op while the pane is hidden. The navigation lists are built once on a background task during route
        /// initialization, so the capture waits until they are populated before publishing them.
        /// </summary>
        internal void RefreshSnapshot()
        {
            if (!Active || content == null || navigationDataCaptured)
                return;

            // The lists are populated on a background task during Initialize; capture them once they appear.
            if (content.Stations.IsDefaultOrEmpty && content.Platforms.IsDefaultOrEmpty && content.Sidings.IsDefaultOrEmpty)
                return;
            navigationDataCaptured = true;
            snapshot = snapshot with { Stations = ToRows(content.Stations), Platforms = ToRows(content.Platforms), Sidings = ToRows(content.Sidings) };
        }

        /// <summary>Centers and highlights the map on the station at the given list index. Safe to call from the WPF UI thread.</summary>
        internal void NavigateToStation(int index, RouteNavigationToken routeIdentity) => Navigate(Tab.Stations, RouteNavigationKind.Station, index, routeIdentity);

        /// <summary>Centers and highlights the map on the platform at the given list index. Safe to call from the WPF UI thread.</summary>
        internal void NavigateToPlatform(int index, RouteNavigationToken routeIdentity) => Navigate(Tab.Platforms, RouteNavigationKind.Platform, index, routeIdentity);

        /// <summary>Centers and highlights the map on the siding at the given list index. Safe to call from the WPF UI thread.</summary>
        internal void NavigateToSiding(int index, RouteNavigationToken routeIdentity) => Navigate(Tab.Sidings, RouteNavigationKind.Siding, index, routeIdentity);

        private void Navigate(Tab tab, RouteNavigationKind kind, int index, RouteNavigationToken routeIdentity)
        {
            if (index < 0)
                return;

            QueueNavigation(tab, routeIdentity, current => current.NavigateTo(kind, index));
        }

        /// <summary>
        /// Navigates to an item in the selected rail or road database and pins its details. Safe to call from
        /// the WPF UI thread: parsing happens inline and navigation is marshaled onto the game thread.
        /// </summary>
        internal void SearchTrackItemByIndex(string searchText, bool searchRoads, RouteNavigationToken routeIdentity)
        {
            if (!int.TryParse(searchText, out int index) || index < 0)
            {
                LogInvalidTrackItemIndex(Logger);
                return;
            }

            QueueNavigation(Tab.TrackItem, routeIdentity, current => current.NavigateToTrackItem(index, searchRoads));
        }

        /// <summary>
        /// Navigates the map to the track node with the given index, fitting, highlighting, and pinning its
        /// details. When <paramref name="searchRoads"/> is true the search targets road nodes; otherwise rail
        /// nodes. Safe to call from the WPF UI thread: the parse happens inline and the navigation is marshaled
        /// onto the game thread.
        /// </summary>
        internal void SearchTrackNodeByIndex(string searchText, bool searchRoads, RouteNavigationToken routeIdentity)
        {
            if (!int.TryParse(searchText, out int nodeIndex) || nodeIndex < 0)
            {
                LogInvalidTrackNodeIndex(Logger);
                return;
            }

            QueueNavigation(Tab.TrackNode, routeIdentity, current => current.NavigateToTrackNode(nodeIndex, searchRoads));
        }

        private void QueueNavigation(Tab tab, RouteNavigationToken routeIdentity, Func<ToolboxContent, bool> navigate)
        {
            gameThreadInvoker(() =>
            {
                if (content == null || !ReferenceEquals(snapshot.RouteIdentity, routeIdentity))
                {
                    LogNavigationRouteUnavailable(Logger);
                    return;
                }

                if (navigate(content))
                {
                    ImmutableArray<ToolWindowRow> rows = ToolWindowSnapshotFactory.FromProvider(content.PinnedNavigationInfo).Rows;
                    snapshot = snapshot with { Results = snapshot.Results.SetItem(tab, rows) };
                }
            });
        }

        private static ImmutableArray<RouteNavigationRow> ToRows(ImmutableArray<RouteNavigationItem> items)
        {
            if (items.IsDefaultOrEmpty)
                return ImmutableArray<RouteNavigationRow>.Empty;

            ImmutableArray<RouteNavigationRow>.Builder builder = ImmutableArray.CreateBuilder<RouteNavigationRow>(items.Length);
            foreach (RouteNavigationItem item in items)
                builder.Add(new RouteNavigationRow(item.Index, item.Name, item.GroupName));
            return builder.ToImmutable();
        }
    }
}
