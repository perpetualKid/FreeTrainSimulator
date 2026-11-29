using System;

using FreeTrainSimulator.Graphics.MapView;

namespace FreeTrainSimulator.Toolbox.ToolWindows
{
    /// <summary>Publishes live or frozen map hover details without changing the map's hover providers.</summary>
    internal sealed class MapInspectorToolWindow
    {
        private readonly Action<Action> gameThreadInvoker;
        private ITrackNodeInfoContext trackNodeContext;
        private ITrackItemInfoContext trackItemContext;
        private volatile MapInspectorSnapshot snapshot = MapInspectorSnapshot.Empty;

        private volatile bool active;

        internal MapInspectorToolWindow(Action<Action> gameThreadInvoker)
        {
            this.gameThreadInvoker = gameThreadInvoker ?? throw new ArgumentNullException(nameof(gameThreadInvoker));
        }

        public bool Active
        {
            get => active;
            set => active = value;
        }

        internal MapInspectorSnapshot CaptureSnapshot() => snapshot;

        internal void UpdateContexts(ITrackNodeInfoContext trackNode, ITrackItemInfoContext trackItem)
        {
            trackNodeContext = trackNode;
            trackItemContext = trackItem;
            snapshot = MapInspectorSnapshot.Empty;
        }

        internal void RefreshSnapshot()
        {
            if (Active && !snapshot.IsFrozen)
                PublishHover(false);
        }

        /// <summary>Toggles the inspector on the game thread, capturing current providers even while hidden.</summary>
        internal void ToggleFreeze() => PublishHover(!snapshot.IsFrozen);

        /// <summary>Resumes only the capture the shell saw when it requested live inspection.</summary>
        internal void RequestResumeLiveInspection()
        {
            MapInspectorSnapshot frozen = snapshot;
            if (frozen.IsFrozen)
            {
                gameThreadInvoker(() =>
                {
                    if (ReferenceEquals(snapshot, frozen))
                        PublishHover(false);
                });
            }
        }

        private void PublishHover(bool freeze)
        {
            MapInspectorSnapshot previous = snapshot;
            ToolWindowSnapshot track = ToolWindowSnapshotFactory.FromProvider(trackNodeContext?.TrackNodeInfo, previous.Track);
            ToolWindowSnapshot item = ToolWindowSnapshotFactory.FromProvider(trackItemContext?.TrackItemInfo, previous.Item);
            if (ReferenceEquals(track, ToolWindowSnapshot.Empty) && ReferenceEquals(item, ToolWindowSnapshot.Empty))
                snapshot = MapInspectorSnapshot.Empty;
            else if (freeze != previous.IsFrozen || !ReferenceEquals(track, previous.Track) || !ReferenceEquals(item, previous.Item))
                snapshot = new MapInspectorSnapshot(track, item, freeze);
        }
    }

    /// <summary>An immutable pair of hover groups captured on the game thread.</summary>
    internal sealed record MapInspectorSnapshot
    {
        public static MapInspectorSnapshot Empty { get; } = new MapInspectorSnapshot(ToolWindowSnapshot.Empty, ToolWindowSnapshot.Empty, false);

        /// <summary>Details of the track or road under the pointer.</summary>
        public ToolWindowSnapshot Track { get; }

        /// <summary>Details of the nearby map item, if present.</summary>
        public ToolWindowSnapshot Item { get; }

        /// <summary>Whether the inspector is holding these rows instead of following the pointer.</summary>
        public bool IsFrozen { get; }

        public MapInspectorSnapshot(ToolWindowSnapshot track, ToolWindowSnapshot item, bool isFrozen)
        {
            Track = track;
            Item = item;
            IsFrozen = isFrozen;
        }
    }
}