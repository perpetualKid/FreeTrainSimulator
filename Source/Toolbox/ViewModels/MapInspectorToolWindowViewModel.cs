using System;
using System.Collections.ObjectModel;

using FreeTrainSimulator.Toolbox.ToolWindows;

namespace FreeTrainSimulator.Toolbox.ViewModels
{
    internal sealed class MapInspectorToolWindowViewModel : PollingToolWindowViewModel
    {
        private readonly MapInspectorToolWindow toolWindow;
        private MapInspectorSnapshot rendered = MapInspectorSnapshot.Empty;

        public MapInspectorToolWindowViewModel(MapInspectorToolWindow toolWindow, ToolWindowRefreshScheduler scheduler)
            : base(scheduler, ToolWindowRefreshScheduler.BaseInterval)
        {
            this.toolWindow = toolWindow ?? throw new ArgumentNullException(nameof(toolWindow));
            ResumeLiveInspectionCommand = new RelayCommand(_ => toolWindow.RequestResumeLiveInspection(), _ => toolWindow.CaptureSnapshot().IsFrozen);
        }

        public ObservableCollection<DebugToolWindowRowViewModel> TrackRows { get; } = new ObservableCollection<DebugToolWindowRowViewModel>();

        public ObservableCollection<DebugToolWindowRowViewModel> ItemRows { get; } = new ObservableCollection<DebugToolWindowRowViewModel>();

        public bool IsFrozen => rendered.IsFrozen;

        public RelayCommand ResumeLiveInspectionCommand { get; }

        protected override void OnStarted() => toolWindow.Active = true;

        protected override void OnStopped() => toolWindow.Active = false;

        protected override void Refresh()
        {
            MapInspectorSnapshot current = toolWindow.CaptureSnapshot();
            if (!ReferenceEquals(current.Track, rendered.Track))
                DebugToolWindowRowViewModel.Sync(TrackRows, current.Track.Rows);
            if (!ReferenceEquals(current.Item, rendered.Item))
                DebugToolWindowRowViewModel.Sync(ItemRows, current.Item.Rows);
            bool freezeChanged = current.IsFrozen != rendered.IsFrozen;
            rendered = current;
            if (freezeChanged)
            {
                OnPropertyChanged(nameof(IsFrozen));
                ResumeLiveInspectionCommand.RaiseCanExecuteChanged();
            }
        }
    }
}